using Microsoft.EntityFrameworkCore;
using Platform.Laboratories.Domain.Contracts;
using Platform.Laboratories.Domain.Enums;
using Platform.Laboratories.Domain.Models;
using Platform.Laboratories.Domain.Rules;

namespace Platform.Laboratories.Infrastructure.Persistence;

public sealed class RevisionDecisionStore(
    IDbContextFactory<LaboratoriesDbContext> contexts,
    TimeProvider clock) : IRevisionDecisionStore
{
    public async Task<DecisionSaveResult> SaveDecisionAsync(
        RevisionDecisionRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request is null || request.RevisionId == Guid.Empty || request.ReviewerId == Guid.Empty ||
            request.ExpectedVersion < 1 || !RevisionContentHash.IsValid(request.ExpectedContentHash) ||
            request.Decision is not (RevisionReviewDecision.Approved or RevisionReviewDecision.ReturnedForChanges))
            return new DecisionSaveResult.Failure(RevisionChangeOutcome.InvalidInput);

        var result = await PersistenceOperation.RunAsync(
            () => SaveValidatedDecisionAsync(request, cancellationToken), cancellationToken);
        return result switch
        {
            PersistenceResult<DecisionSaveResult>.Success success => success.Value,
            PersistenceResult<DecisionSaveResult>.Canceled =>
                new DecisionSaveResult.Failure(RevisionChangeOutcome.OperationCanceled),
            _ => new DecisionSaveResult.Failure(RevisionChangeOutcome.StorageFailure)
        };
    }

    private async Task<DecisionSaveResult> SaveValidatedDecisionAsync(
        RevisionDecisionRequest request, CancellationToken cancellationToken)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellationToken);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var revision = await context.LabRevisions.AsNoTracking().SingleOrDefaultAsync(
            value => value.Id == request.RevisionId, cancellationToken);
        if (revision is null)
            return new DecisionSaveResult.Failure(RevisionChangeOutcome.RevisionNotFound);

        var policy = await context.CoursePublishPolicies
            .FromSqlInterpolated($"""
                SELECT "CourseId", "RequiresIndependentApproval"
                FROM laboratories."CoursePublishPolicies"
                WHERE "CourseId" = {revision.CourseId}
                FOR SHARE
                """)
            .AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (policy is null)
            return new DecisionSaveResult.Failure(RevisionChangeOutcome.PolicyMissing);

        var outcome = revision.Decide(request.ReviewerId, request.ExpectedVersion,
            request.ExpectedContentHash, request.Decision, policy);
        if (outcome != RevisionChangeOutcome.Applied)
            return new DecisionSaveResult.Failure(outcome);

        var recordResult = RevisionDecisionRecord.Create(
            Guid.NewGuid(), revision.Id, request.ReviewerId, request.Decision,
            clock.GetUtcNow(), revision.ContentHash, policy.RequiresIndependentApproval);
        if (recordResult is not RevisionDecisionRecord.CreationResult.Success created)
            return new DecisionSaveResult.Failure(RevisionChangeOutcome.InvalidInput);

        // Compare and update in one statement: a stale version affects zero rows.
        // The explicit transaction includes this update and the history insert.
        var updated = await context.LabRevisions
            .Where(value => value.Id == request.RevisionId && value.RowVersion == request.ExpectedVersion)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(value => value.Status, revision.Status)
                .SetProperty(value => value.RowVersion, revision.RowVersion), cancellationToken);
        if (updated == 0)
            return new DecisionSaveResult.Failure(RevisionChangeOutcome.ConcurrencyConflict);

        context.RevisionDecisions.Add(created.Value);
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return new DecisionSaveResult.Success(created.Value.Id, revision.RowVersion, revision.Status);
    }
}
