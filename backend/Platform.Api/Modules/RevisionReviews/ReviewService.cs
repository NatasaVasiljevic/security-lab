using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Platform.Api.Security.RevisionAuthorization;
using Platform.Audit.Contracts;
using Platform.Identity.Interfaces.Accounts;
using Platform.Identity.Models.Audit;
using Platform.Access.Contracts;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Laboratories.Domain.Enums;
using Platform.Laboratories.Domain.Models;
using Platform.Laboratories.Domain.Rules;
using Platform.Laboratories.Infrastructure.Persistence;

namespace Platform.Api.Modules.RevisionReviews;

public sealed class ReviewService(
    IDbContextFactory<LaboratoriesDbContext> contexts,
    IAccessDecision access,
    IPublicationSource publication,
    TimeProvider clock,
    ITransactionalAuditWriter audit,
    ILogger<ReviewService> logger,
    IAccountEmailReader? emails = null)
{
    public const string ReadAction = "revision.read";
    public const string PendingAction = "revision.pending.reviews";
    public const string MineAction = "revision.mine";

    public Task<IResult> ApplyAsync(Guid id, Guid actor, SubjectRef subject, ReviewCommand command,
        string traceId, CancellationToken ct) =>
        Guarded(() => ApplyCoreAsync(id, actor, subject, command, traceId, ct), logger, traceId, ct);

    public Task<IResult> GetAsync(Guid id, SubjectRef subject, string traceId, CancellationToken ct) =>
        Guarded(() => GetCoreAsync(id, subject, traceId, ct), logger, traceId, ct);

    public Task<IResult> ListAsync(Guid? course, Guid actor, SubjectRef subject, bool pending,
        string traceId, CancellationToken ct) =>
        Guarded(() => ListCoreAsync(course, actor, subject, pending, traceId, ct), logger, traceId, ct);

    /// <summary>
    /// Every REV-05 entry point returns a result: a failure anywhere in the request (context, locks, reads,
    /// Access, Audit) becomes 500 storage_failure. Before the commit the open transaction is rolled back on disposal.
    /// After a successful commit only building the response can still fail: the client then gets 500 although the
    /// decision and its Audit record are stored, and a retry with the same Idempotency-Key returns that decision.
    /// </summary>
    internal static async Task<IResult> Guarded(Func<Task<IResult>> operation, ILogger? log, string traceId,
        CancellationToken ct)
    {
        var result = await PersistenceOperation.RunAsync(operation, ct);
        if (result is PersistenceResult<IResult>.Success done)
            return done.Value;
        if (result is PersistenceResult<IResult>.Canceled)
            return Error(499, "request_canceled");
        log?.LogWarning("REV request could not be completed. CorrelationId: {CorrelationId}", traceId);
        return Error(500, "storage_failure");
    }

    private async Task<IResult> ApplyCoreAsync(Guid id, Guid actor, SubjectRef subject, ReviewCommand command,
        string traceId, CancellationToken ct)
    {
        if (!await Allows(subject, "revision." + command.Action, id, traceId, ct) ||
            !await Allows(subject, ReadAction, id, traceId, ct))
            return Error(403, "forbidden");

        await using var db = await contexts.CreateDbContextAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Serialize decisions and retries on the same revision before inspecting the receipt.
        var revision = await db.LabRevisions.FromSqlInterpolated($"""
            SELECT * FROM laboratories."LabRevisions" WHERE "Id" = {id} FOR UPDATE
            """).SingleOrDefaultAsync(ct);
        if (revision is null)
            return Error(404, "not_found");
        if (command.Action == "submit" && revision.AuthorId != actor)
            return Error(403, "forbidden");

        var prior = await db.ReviewOperations.FindAsync([id, actor, command.Key], ct);
        if (prior is not null)
        {
            if (!Matches(prior, command))
                return Error(409, "idempotency_key_reused");

            return Results.Ok(await Detail(db, revision, subject, traceId, ct, prior));
        }

        if (revision.RowVersion != command.Version || revision.ContentHash != command.Hash)
            return Error(409, "revision_changed");

        var policy = await db.CoursePublishPolicies.FromSqlInterpolated($"""
            SELECT * FROM laboratories."CoursePublishPolicies"
            WHERE "CourseId" = {revision.CourseId} FOR SHARE
            """).SingleOrDefaultAsync(ct);
        if (policy is null)
            return Error(409, "policy_missing");

        var decision = command.Action == "approve"
            ? RevisionReviewDecision.Approved : RevisionReviewDecision.ReturnedForChanges;
        var outcome = command.Action == "submit"
            ? revision.SubmitForReview(command.Version)
            : revision.Decide(actor, command.Version, command.Hash, decision, policy);
        if (outcome != RevisionChangeOutcome.Applied)
            return outcome == RevisionChangeOutcome.SelfApprovalForbidden
                ? Error(403, "self_approval_forbidden") : Error(409, "invalid_state");

        PublicationCandidate? candidate = null;
        byte[]? snapshot = null;
        int? number = null;
        if (command.Action == "approve")
        {
            candidate = await publication.LoadAndValidateAsync(id, ct);
            if (candidate is null || candidate.LaboratoryId == Guid.Empty)
                return Error(503, "publication_unavailable");
            if (candidate.Errors.Count > 0)
                return Results.Json(new { code = "validation_failed", errors = candidate.Errors }, statusCode: 422);

            snapshot = candidate.Snapshot.ToArray();
            if (RevisionContentHash.Compute(snapshot) is not RevisionContentHash.ComputationResult.Success hash ||
                hash.Value != command.Hash)
                return Error(409, "revision_changed");

            // Two revisions of the same laboratory can be approved concurrently.
            var scope = "rev05:" + candidate.LaboratoryId.ToString("D");
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock(hashtextextended({scope}, 0))", ct);
            var lastNumber = await db.ReviewOperations.Where(value => value.LaboratoryId == candidate.LaboratoryId)
                .MaxAsync(value => value.Number, ct) ?? 0;
            if (lastNumber == int.MaxValue)
                return Error(409, "revision_number_exhausted");
            number = lastNumber + 1;
        }

        var now = clock.GetUtcNow().ToUniversalTime();
        var operation = new ReviewOperation
        {
            Id = Guid.NewGuid(), RevisionId = id, ActorId = actor, Key = command.Key, Action = command.Action,
            Hash = command.Hash, Version = command.Version, Comment = command.Comment, At = now,
            LaboratoryId = candidate?.LaboratoryId, Number = number, Snapshot = snapshot
        };
        if (command.Action != "submit")
        {
            var record = RevisionDecisionRecord.Create(operation.Id, id, actor, decision,
                now, command.Hash, policy.RequiresIndependentApproval);
            if (record is not RevisionDecisionRecord.CreationResult.Success created)
                return Error(500, "storage_failure");
            db.RevisionDecisions.Add(created.Value);
        }
        db.ReviewOperations.Add(operation);
        // Persistence failures are explicit results. Disposing the transaction rolls back every change.
        if (await PersistenceOperation.RunAsync(() => db.SaveChangesAsync(ct), ct) is not PersistenceResult<int>.Success)
            return await SaveFailure(id, command.Version, ct);

        var draft = RevisionAuditEventFactory.CreateCompletedEvent(command.Action, operation.Id,
            revision.Id, revision.CourseId, revision.AuthorId, command.Hash, operation.LaboratoryId, operation.Number);
        if (draft is not AuditMappingResult<AuditEventDraft>.Success createdDraft)
        {
            var reason = draft is AuditMappingResult<AuditEventDraft>.Failure failure
                ? failure.Reason : AuditRejectionCode.InvalidDetailValue;
            logger.LogError("REV audit data could not be prepared. Reason: {Reason}. CorrelationId: {CorrelationId}",
                reason, traceId);
            return Error(503, "audit_unavailable");
        }
        var recorded = await audit.WriteAsync(createdDraft.Value, new AuditContext(AuditActor.ForUser(actor), traceId),
            transaction.GetDbTransaction(), ct);
        if (!recorded.IsRecorded)
            return Error(503, "audit_unavailable");
        if (await PersistenceOperation.RunAsync(async () =>
            {
                await transaction.CommitAsync(ct);
                return true;
            }, ct) is not PersistenceResult<bool>.Success)
            return Error(500, "storage_failure");

        return Results.Ok(await Detail(db, revision, subject, traceId, ct, operation));
    }

    private async Task<IResult> GetCoreAsync(Guid id, SubjectRef subject, string traceId, CancellationToken ct)
    {
        if (!await Allows(subject, ReadAction, id, traceId, ct))
            return Error(404, "not_found");
        await using var db = await contexts.CreateDbContextAsync(ct);
        var revision = await db.LabRevisions.AsNoTracking().SingleOrDefaultAsync(value => value.Id == id, ct);
        return revision is null ? Error(404, "not_found") :
            Results.Ok(await Detail(db, revision, subject, traceId, ct));
    }

    private async Task<IResult> ListCoreAsync(Guid? course, Guid actor, SubjectRef subject, bool pending,
        string traceId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var query = db.LabRevisions.AsNoTracking();
        query = pending ? query.Where(value => value.Status == LabRevisionStatus.InReview)
            : query.Where(value => value.AuthorId == actor);
        if (course is Guid courseId)
            query = query.Where(value => value.CourseId == courseId);

        var visible = new List<(LabRevision Revision, List<HistoryEntry> History)>();
        foreach (var revision in await query.OrderBy(value => value.Id).ToListAsync(ct))
        {
            if (await Allows(subject, pending ? PendingAction : MineAction, revision.Id, traceId, ct))
                visible.Add((revision, await History(db, revision.Id, revision.RowVersion - 1, ct)));
        }
        var names = await Names(visible.Select(item => item.Revision.AuthorId), ct);
        return Results.Ok(visible.Select(item => Summary(item.Revision, item.History, names)).ToList());
    }

    private async Task<ReviewDetail> Detail(LaboratoriesDbContext db, LabRevision revision, SubjectRef subject,
        string traceId, CancellationToken ct, ReviewOperation? receipt = null)
    {
        var version = receipt is null ? revision.RowVersion : receipt.Version + 1;
        var history = await History(db, revision.Id, version - 1, ct);
        var policy = await db.CoursePublishPolicies.FindAsync([revision.CourseId], ct);
        var status = receipt?.Action switch
        {
            "submit" => LabRevisionStatus.InReview,
            "return" => LabRevisionStatus.Draft,
            "approve" => LabRevisionStatus.Published,
            _ => revision.Status
        };
        var author = Guid.TryParse(subject.Id, out var actor) && actor == revision.AuthorId;
        var actions = new List<string>();
        if (policy is not null)
        {
            if (status == LabRevisionStatus.Draft && author &&
                await Allows(subject, "revision.submit", revision.Id, traceId, ct))
                actions.Add("submit");
            if (status == LabRevisionStatus.InReview)
            {
                if ((!author || !policy.RequiresIndependentApproval) &&
                    await Allows(subject, "revision.approve", revision.Id, traceId, ct))
                    actions.Add("approve");
                if (await Allows(subject, "revision.return", revision.Id, traceId, ct))
                    actions.Add("return");
            }
        }
        var names = await Names(history.Select(entry => entry.ActorId).Append(revision.AuthorId), ct);
        var summary = Summary(revision, history, names, status);
        var definition = await db.ReviewDefinitions.AsNoTracking()
            .SingleOrDefaultAsync(value => value.RevisionId == revision.Id, ct);
        ReviewPreview? preview = null;
        if (definition is not null)
        {
            summary = summary with { LabId = definition.LaboratoryId, UpdatedAt = summary.UpdatedAt ?? definition.CreatedAt };
            // Corrupt stored content has no preview; the validator rejects it on approve. Raw bytes are never exposed.
            if (await PublicationDefinition.ReadStoredAsync(definition.Content, ct) is { } content)
            {
                summary = summary with { LabTitle = content.Title ?? summary.LabTitle };
                preview = new ReviewPreview(content.Type, content.Goal, content.Events, content.Question);
            }
        }
        return new ReviewDetail(summary, receipt?.Hash ?? revision.ContentHash,
            version.ToString(CultureInfo.InvariantCulture), new ReviewPolicy(policy?.RequiresIndependentApproval ?? true),
            actions, history.Select(entry => new ReviewDecision(entry.Id, DecisionType(entry.Action),
                Person(entry.ActorId, names), entry.At, entry.Comment, entry.Hash, entry.Number)).ToArray(), preview);
    }

    private static Task<List<HistoryEntry>> History(LaboratoriesDbContext db, Guid id, long maxVersion, CancellationToken ct) =>
        db.ReviewOperations.Where(entry => entry.RevisionId == id && entry.Version <= maxVersion)
            .OrderBy(entry => entry.Version).Select(entry => new HistoryEntry(entry.Id, entry.ActorId,
                entry.Action, entry.At, entry.Comment, entry.Hash, entry.Number, entry.LaboratoryId)).ToListAsync(ct);

    private static ReviewSummary Summary(LabRevision revision, List<HistoryEntry> history,
        IReadOnlyDictionary<Guid, string> names, LabRevisionStatus? status = null)
    {
        var last = history.LastOrDefault();
        var published = history.LastOrDefault(entry => entry.Number.HasValue);
        return new ReviewSummary(revision.Id, published?.LaboratoryId, "Revizija " + revision.Id,
            revision.CourseId, revision.CourseId.ToString(), (status ?? revision.Status).ToString(),
            published?.Number, Person(revision.AuthorId, names), history.LastOrDefault(entry => entry.Action == "submit")?.At, last?.At);
    }

    private async Task<bool> Allows(SubjectRef subject, string action, Guid id, string traceId, CancellationToken ct) =>
        (await access.DecideAsync(new AccessRequest(subject, action, new ResourceRef("revision", id.ToString("D")),
            traceId), ct)).Outcome == AccessOutcome.Allow;

    public static bool Matches(ReviewOperation prior, ReviewCommand command) =>
        prior.Action == command.Action && prior.Version == command.Version && prior.Hash == command.Hash &&
        prior.Comment == command.Comment;

    public static IResult Error(int status, string code) => Results.Json(new { code }, statusCode: status);

    /// <summary>
    /// A failed save is a conflict when the revision moved past the expected version, otherwise a storage failure.
    /// The row lock normally rules out the conflict; a fresh context reads the committed version.
    /// </summary>
    private async Task<IResult> SaveFailure(Guid id, long expectedVersion, CancellationToken ct)
    {
        var current = await PersistenceOperation.RunAsync(async () =>
        {
            await using var fresh = await contexts.CreateDbContextAsync(ct);
            return await fresh.LabRevisions.AsNoTracking().Where(value => value.Id == id)
                .Select(value => (long?)value.RowVersion).SingleOrDefaultAsync(ct);
        }, ct);
        return current is PersistenceResult<long?>.Success { Value: var version } && version != expectedVersion
            ? Error(409, "revision_changed")
            : Error(500, "storage_failure");
    }

    /// <summary>
    /// The account e-mail from Identity; the ID when the account does not exist, no reader is wired, or the
    /// lookup fails. Display names are not security relevant, so a failed lookup must not fail the read.
    /// </summary>
    private async Task<IReadOnlyDictionary<Guid, string>> Names(IEnumerable<Guid> ids, CancellationToken ct)
    {
        if (emails is null)
            return new Dictionary<Guid, string>();
        var accountIds = ids.Distinct().ToArray();
        var result = await PersistenceOperation.RunAsync(() => emails.FindEmailsAsync(accountIds, ct), ct);
        if (result is PersistenceResult<IReadOnlyDictionary<Guid, string>>.Success found)
            return found.Value;
        if (result is PersistenceResult<IReadOnlyDictionary<Guid, string>>.Failure)
            logger.LogWarning("REV account e-mails could not be read; showing account IDs.");
        return new Dictionary<Guid, string>();
    }

    private static ReviewPerson Person(Guid id, IReadOnlyDictionary<Guid, string> names) =>
        new(id, names.TryGetValue(id, out var email) && !string.IsNullOrWhiteSpace(email) ? email : id.ToString());
    private static string DecisionType(string action) => action switch
    {
        "submit" => "Submitted",
        "approve" => "Approved",
        _ => "Returned"
    };

    private sealed record HistoryEntry(Guid Id, Guid ActorId, string Action, DateTimeOffset At, string? Comment,
        string Hash, int? Number, Guid? LaboratoryId);
}
