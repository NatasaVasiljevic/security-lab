using Platform.Audit.Contracts;
using Platform.SessionSecurity.Contracts;
using Platform.SessionSecurity.Domain;

// IDN-22 TIM 09
namespace Platform.Api.Modules.SessionSecurity.LoginHistory;

/// <summary>
/// IDN-22: <see cref="ILoginHistorySource"/> over the real audit trail (<c>auth.login</c> events).
/// SEC-01: the subject filter is applied in SQL by <see cref="IAccountLoginEventReader"/>; there is no
/// extra filtering in memory. A subject that is not a Guid has no events (an empty list; nothing is raised).
/// The full source address stays on the server; the core masks it (AUD-19).
/// #323: nothing here raises an error. A read the audit reader answers with
/// <see cref="AccountLoginEventReadStatus.Invalid"/>, or an unknown outcome filter, gives an empty list and
/// never another account's events (fail-closed). The core validates the query before it calls this source, so
/// this happens only on a programming error; <see cref="ILoginHistorySource"/> has no failure result yet.
/// </summary>
internal sealed class AuditLoginHistorySource(IAccountLoginEventReader reader) : ILoginHistorySource
{
    public async ValueTask<IReadOnlyList<LoginEvent>> FindAsync(
        string subjectId,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        LoginOutcomeFilter? outcome,
        int skip,
        int take,
        CancellationToken cancellationToken = default)
    {
        if (!Guid.TryParse(subjectId, out var accountId) || accountId == Guid.Empty)
        {
            return [];
        }

        if (!TryMapOutcome(outcome, out var auditOutcome))
        {
            return [];
        }

        var result = await reader.ReadAsync(
            accountId, fromUtc, toUtc, auditOutcome, skip, take, cancellationToken);
        if (result.Status != AccountLoginEventReadStatus.Ok)
        {
            return [];
        }

        return result.Events
            .Select(loginEvent => new LoginEvent(
                subjectId,
                loginEvent.OccurredAt,
                loginEvent.Outcome == AuditOutcome.Success,
                loginEvent.SourceAddress))
            .ToArray();
    }

    private static bool TryMapOutcome(LoginOutcomeFilter? outcome, out AuditOutcome? auditOutcome)
    {
        auditOutcome = outcome switch
        {
            LoginOutcomeFilter.Succeeded => AuditOutcome.Success,
            LoginOutcomeFilter.Failed => AuditOutcome.Failure,
            _ => null,
        };

        // An unknown filter must not widen the read to every outcome.
        return outcome is null || auditOutcome is not null;
    }
}
