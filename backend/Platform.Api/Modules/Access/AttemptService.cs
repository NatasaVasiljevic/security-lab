using Platform.Access.Contracts;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;

namespace Platform.Api.Modules.Access;

public sealed class AttemptService(IAccountReader accounts, IAttemptStore store,
    IAccessDecision decisions, ISecurityAudit audit, TimeProvider clock, ILogger<AttemptService> logger,
    AttemptPolicy? boundary = null,
    AttemptReviewAuthorization? reviewAuthorization = null)
{
    public const int MaxAnswerLength = 4000;
    public async Task<OperationResult> Execute(Guid? actor, Guid id, UpdateDraftRequest? update,
        string correlation, CancellationToken ct = default, Func<CancellationToken, ValueTask<PortStatus>>? validateSession = null,
        string? authorizationAction = null)
    {
        using var diagnostics = CourseworkDependency.Observe(logger, correlation);
        var action = update is null ? AttemptPolicy.Read : AttemptPolicy.Update;
        var decisionAction = authorizationAction ?? action;
        Guid? course = null;
        int? before = null;
        async ValueTask<OperationResult> Finish(int status, string reason, object? value = null, int? after = null)
        {
            // Access audits the authorization decision; ATT handles required mutation audit.
            await CourseworkDiagnosticAudit.WriteAsync(audit, new(clock.GetUtcNow(), correlation, actor, decisionAction, id, course,
                status == 200 ? "ALLOW" : status == 409 ? "CONFLICT" : "DENY", reason, AttemptPolicy.PolicyVersion, before, after), logger);
            return new(status, value);
        }
        if (actor is null || actor == Guid.Empty) return await Finish(401, "UNAUTHENTICATED");
        if (id == Guid.Empty || (update is not null && (string.IsNullOrWhiteSpace(update.Answer) ||
            update.Answer.Length > MaxAnswerLength || update.ExpectedVersion < 1)))
            return await Finish(400, "INVALID_INPUT");
        if (ct.IsCancellationRequested) return await Finish(404, "REQUEST_CANCELLED");
        var account = await accounts.FindAccountAsync(actor.Value, ct);
        if (account.Status != PortStatus.Ok || account.Value is not { IsActive: true } || account.Value.Id != actor)
            return await Finish(404, account.Status == PortStatus.Unavailable ? "IDENTITY_UNAVAILABLE" : "ACCOUNT_INACTIVE");
        var snapshot = await store.FindAttemptAsync(id, ct);
        if (snapshot.Status != PortStatus.Ok || snapshot.Value is null || snapshot.Value.Id != id)
            return await Finish(404, snapshot.Status == PortStatus.Unavailable ? "ATTEMPT_UNAVAILABLE" : "RESOURCE_NOT_FOUND");
        var a = snapshot.Value;
        course = a.CourseId;
        before = a.Version;
        var request = new AccessRequest(new(actor.Value.ToString("D"), AccountState.Active), decisionAction,
            new("attempt", id.ToString()), correlation);
        var reviewing = decisionAction == AttemptPolicy.Review;
        if (reviewing && (boundary is null || reviewAuthorization is null || update is not null))
            return await Finish(404, "ACCESS_DENIED");

        async ValueTask<(AccessDecision? Decision, AttemptSnapshot? Approved)> DecideAsync()
        {
            if (reviewing && reviewAuthorization is not null)
                return await reviewAuthorization.AuthorizeAsync(decisions, request, ct);
            return (await decisions.DecideAsync(request, ct), null);
        }

        var authorization = await CourseworkDependency.ReadAsync(DecideAsync);
        if (ct.IsCancellationRequested) return await Finish(404, "REQUEST_CANCELLED");
        if (authorization.IsFailed || authorization.ValueOrDefault.Decision is not { } decision)
            return await Finish(404, "DECISION_UNAVAILABLE");
        if (decision.DenialReason == AccessDenialReason.PolicyError)
        {
            CourseworkDependency.ReportDecisionFailure("ACC-04", correlation);
            return await Finish(404, "DECISION_UNAVAILABLE");
        }
        if (decision.Outcome != AccessOutcome.Allow) return await Finish(404, "ACCESS_DENIED");
        if (reviewing)
        {
            var approved = authorization.ValueOrDefault.Approved;
            if (approved is null || approved != a || approved.State != AttemptState.AwaitingManualReview)
                return await Finish(404, "AUTHORIZATION_SNAPSHOT_CHANGED");
            a = approved;
        }
        if (authorizationAction == AttemptPolicy.Read && a.OwnerId != actor) return await Finish(404, "ACCESS_DENIED");
        if (boundary is not null)
        {
            if (!await boundary.CheckSnapshotAsync(actor.Value, a, reviewing ? AttemptPolicy.Review : action, ct)) return await Finish(404, "AUTHORIZATION_CHANGED");
            var current = await store.FindAttemptAsync(id, ct);
            if (current.Value != a)
            {
                // Reveal a version conflict only when the SAME scope/state/owner is still authorized.
                var versionOnly = update is not null && current.Status == PortStatus.Ok && current.Value is { } now &&
                    now.Id == a.Id && now.OwnerId == a.OwnerId && now.CourseId == a.CourseId && now.State == a.State &&
                    await boundary.CheckSnapshotAsync(actor.Value, now, action, ct);
                return await Finish(versionOnly ? 409 : 404, "AUTHORIZATION_SNAPSHOT_CHANGED");
            }
        }
        async ValueTask<OperationResult?> SessionFailure()
        {
            if (ct.IsCancellationRequested) return await Finish(404, "REQUEST_CANCELLED");
            var status = validateSession is null ? PortStatus.Ok : await validateSession(ct);
            if (ct.IsCancellationRequested) return await Finish(404, "REQUEST_CANCELLED");
            return status switch
            {
                PortStatus.Ok => null,
                PortStatus.NotFound => await Finish(401, "SESSION_INVALIDATED"),
                _ => await Finish(503, "DEPENDENCY_UNAVAILABLE")
            };
        }
        if (await SessionFailure() is { } sessionFailure) return sessionFailure;
        if (update is null)
        {
            var read = await store.ReadAnswerAsync(a, ct);
            if (boundary is not null && !await boundary.CheckSnapshotAsync(actor.Value, a, reviewing ? AttemptPolicy.Review : action, ct))
                return await Finish(404, "AUTHORIZATION_CHANGED");
            if (await SessionFailure() is { } finalFailure) return finalFailure;
            return !ct.IsCancellationRequested && read.Status == PortStatus.Ok && read.Value is not null && read.Value.Id == id && read.Value.Version == a.Version
                ? await Finish(200, "AUTHORIZED_READ", read.Value) : await Finish(404, "SNAPSHOT_UNAVAILABLE");
        }
        // Only an already-authorized caller learns about stale versions.
        if (update.ExpectedVersion != a.Version) return await Finish(409, "VERSION_CONFLICT");
        var result = await store.UpdateDraftAuthorizedAsync(a, update.ExpectedVersion, update.Answer!, actor.Value, correlation, ct);
        return result.Status switch
        {
            WriteStatus.Updated when result.Value is not null && result.Value.Id == id && result.Value.Version == a.Version + 1
                => await Finish(200, "OWNER_DRAFT_UPDATED", result.Value, result.Value.Version),
            WriteStatus.Conflict => await Finish(409, "VERSION_CONFLICT"),
            _ => await Finish(404, "DRAFT_STORE_UNAVAILABLE")
        };
    }
}
