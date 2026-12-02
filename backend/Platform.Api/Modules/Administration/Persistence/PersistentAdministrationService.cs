using Platform.Access.Contracts;
using Platform.Api.Modules.Access;
using Platform.Api.Modules.Administration.Integration;

namespace Platform.Api.Modules.Administration.Persistence;

/// <summary>
/// Persistent ADM-08 operation boundary. Callers must supply a server-validated actor
/// and the shared Access decision engine. No sign-in or root-provisioning shortcut.
/// </summary>
public sealed class PersistentAdministrationService(string connectionString, IAccountReader accounts,
    IAccessDecision decisions, TimeProvider clock, ILogger<PersistentAdministrationService> logger,
    ITrustedCourseDirectory? courses = null)
{
    public async Task<OperationResult> Execute(Guid? actor, Guid course, string action, string correlation,
        RenameCourseRequest? rename = null, DelegateRequest? delegation = null,
        Guid? grantId = null, RevokeRequest? revoke = null, CancellationToken ct = default, Func<CancellationToken, Task<bool>>? validateSession = null)
    {
        if (ct.IsCancellationRequested) return await Task.FromCanceled<OperationResult>(ct);
        var unavailableStatus = actor is null || actor == Guid.Empty ? 401 : 404;

        OperationResult Unavailable()
        {
            logger.LogWarning("ADM-08 transaction unavailable. CorrelationId: {CorrelationId}", correlation);
            return new(unavailableStatus);
        }

        async ValueTask<OperationResult> RecordDenialAsync(int status, string reason)
        {
            var opened = await PostgresAdministrationSession.OpenAsync(connectionString, accounts, ct);
            if (opened.Value is null) return Unavailable();
            await using var denied = opened.Value;
            var audit = await denied.WriteAsync(new(clock.GetUtcNow(), correlation, actor == Guid.Empty ? null : actor, action,
                grantId ?? course, course, "DENY", reason, "adm08:v1"), ct);
            return audit == AuditWriteStatus.Recorded && await denied.CommitAsync(ct) == AdministrationCommitStatus.Committed
                ? new(status)
                : Unavailable();
        }

        // Translate driver errors during transaction disposal or provider rechecks as well.
        return await PostgresOutcome.TranslateAsync(async () =>
        {
            if (courses is not null && await courses.FindAsync(course, ct) is not { Status: PortStatus.Ok, Value.Active: true })
                return await RecordDenialAsync(unavailableStatus, "COURSE_UNAVAILABLE");
            var opened = await PostgresAdministrationSession.OpenAsync(connectionString, accounts, ct);
            if (opened.Value is null) return Unavailable();

            string reason;
            int status;
            await using (var session = opened.Value)
            {
                var service = new AdministrationService(accounts, session, decisions, session, clock);
                var result = await service.Execute(actor, course, action, correlation, rename, delegation, grantId, revoke, ct);
                // A result is returned only AFTER the transaction and its producer audit commit.
                if (ct.IsCancellationRequested) return await Task.FromCanceled<OperationResult>(ct);
                var sessionValid = validateSession is null || await validateSession(ct);
                var courseValid = courses is null || await courses.FindAsync(course, ct) is { Status: PortStatus.Ok, Value.Active: true };
                if (sessionValid && courseValid)
                    return await session.CommitAsync(ct) == AdministrationCommitStatus.Committed ? result : Unavailable();
                status = sessionValid ? 404 : 401;
                reason = sessionValid ? "COURSE_UNAVAILABLE" : "SESSION_INVALIDATED";
            }
            // Dispose rolled back the attempted change and its audit before saving the denial.
            return await RecordDenialAsync(status, reason);
        }, Unavailable);
    }
}
