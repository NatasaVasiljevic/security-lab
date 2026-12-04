using Microsoft.EntityFrameworkCore;
using Laboratory = Platform.Api.Modules.Laboratories.Domain.Laboratory;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Api.Modules.Laboratories.Application;
using Platform.Laboratories.Domain.Models;
using Platform.Laboratories.Domain.Rules;
using Platform.Laboratories.Infrastructure.Persistence;

namespace Platform.Api.Modules.RevisionReviews;

public sealed class DraftRevisionService(
    IDbContextFactory<LaboratoriesDbContext> contexts,
    ILaboratoryRepository laboratories,
    Platform.Access.Contracts.IAccessDecision access,
    TimeProvider clock,
    ILogger<DraftRevisionService>? logger = null)
{
    public const string CreateAction = "revision.create";

    public Task<IResult> CreateAsync(Guid labId, Guid courseId, Guid actor, SubjectRef subject,
        PublicationDefinition definition, string traceId, CancellationToken ct) =>
        ReviewService.Guarded(() => CreateCoreAsync(labId, courseId, actor, subject, definition, traceId, ct),
            logger, traceId, ct);

    private async Task<IResult> CreateCoreAsync(Guid labId, Guid courseId, Guid actor, SubjectRef subject,
        PublicationDefinition definition, string traceId, CancellationToken ct)
    {
        if (labId == Guid.Empty || courseId == Guid.Empty)
            return ReviewService.Error(400, "invalid_input");

        // An unavailable laboratory store is an explicit result: nothing is written and the caller gets 503.
        if (await PersistenceOperation.RunAsync(() => laboratories.GetByIdAsync(labId, ct), ct)
            is not PersistenceResult<Laboratory?>.Success { Value: var laboratory })
            return ReviewService.Error(503, "laboratory_unavailable");
        if (laboratory is null || laboratory.CreatedBy != actor ||
            laboratory.CourseId == Guid.Empty || laboratory.CourseId != courseId)
            return ReviewService.Error(404, "not_found");

        var decision = await access.DecideAsync(new AccessRequest(subject, CreateAction,
            new ResourceRef("course", laboratory.CourseId.ToString("D")), traceId), ct);
        if (decision.Outcome != AccessOutcome.Allow)
            return ReviewService.Error(403, "forbidden");

        await using var db = await contexts.CreateDbContextAsync(ct);
        if (!await db.CoursePublishPolicies.AnyAsync(value => value.CourseId == laboratory.CourseId, ct))
            return ReviewService.Error(409, "policy_missing");

        var content = definition.Serialize();
        if (RevisionContentHash.Compute(content) is not RevisionContentHash.ComputationResult.Success hash)
            return ReviewService.Error(400, "invalid_input");
        var id = Guid.NewGuid();
        if (LabRevision.Create(id, laboratory.CourseId, actor, hash.Value) is not LabRevision.CreationResult.Success revision)
            return ReviewService.Error(400, "invalid_input");
        db.LabRevisions.Add(revision.Value);
        db.ReviewDefinitions.Add(new ReviewDefinition(id, labId, content, clock.GetUtcNow().ToUniversalTime()));
        if (await PersistenceOperation.RunAsync(() => db.SaveChangesAsync(ct), ct) is not PersistenceResult<int>.Success)
            return ReviewService.Error(500, "storage_failure");

        return Results.Created($"/api/revisions/{id}", new { id, rowVersion = "1", contentHash = hash.Value });
    }
}

public sealed record CreateReviewDraft(Guid LaboratoryId, Guid CourseId, PublicationDefinition? Definition);
