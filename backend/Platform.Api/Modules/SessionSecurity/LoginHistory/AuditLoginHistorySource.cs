using System.Data.Common;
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
/// <see cref="AccountLoginEventReadStatus.Invalid"/>, or an unknown outcome filter, gives
/// <see cref="LoginHistoryCodes.InvalidRequest"/> and never another account's events (fail-closed); a
/// cancelled call gives <see cref="LoginHistoryCodes.Cancelled"/>. The core validates the query before it calls
/// this source, so an invalid read happens only on a programming error.
/// #326: a database error of the reader (Team 12's module, not changed here) is caught here, as
/// RESULT-PATTERN.md allows for technical errors of a dependency, and gives
/// <see cref="LoginHistoryCodes.Unavailable"/> (503 without detail), never an empty history. Only database errors
/// are caught: <see cref="DbException"/> (which includes Npgsql's), <see cref="TimeoutException"/>, and the
/// <see cref="InvalidOperationException"/> in which the EF Core execution strategy wraps either of them (a closed
/// connection or a command timeout arrives that way). The cancellation of the caller propagates, also when the
/// database reports it as an error, and any other error, including an unrelated
/// <see cref="InvalidOperationException"/>, still reaches the host (500). Only the error type is logged, never its
/// message or the error object, which could contain SQL or connection details.
/// </summary>
internal sealed class AuditLoginHistorySource(
    IAccountLoginEventReader reader,
    ILogger<AuditLoginHistorySource> logger) : ILoginHistorySource
{
    public async ValueTask<Result<IReadOnlyList<LoginEvent>>> FindAsync(
        string subjectId,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        LoginOutcomeFilter? outcome,
        int skip,
        int take,
        CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Result<IReadOnlyList<LoginEvent>>.Fail(LoginHistoryCodes.Cancelled);
        }

        // A subject that is not an account has no login events.
        if (!Guid.TryParse(subjectId, out var accountId) || accountId == Guid.Empty)
        {
            return Result<IReadOnlyList<LoginEvent>>.Ok([]);
        }

        if (!TryMapOutcome(outcome, out var auditOutcome))
        {
            return Result<IReadOnlyList<LoginEvent>>.Fail(LoginHistoryCodes.InvalidRequest);
        }

        var read = await TryReadAsync(accountId, fromUtc, toUtc, auditOutcome, skip, take, cancellationToken);
        if (read is not { } result)
        {
            return Result<IReadOnlyList<LoginEvent>>.Fail(LoginHistoryCodes.Unavailable);
        }

        if (result.Status != AccountLoginEventReadStatus.Ok)
        {
            return Result<IReadOnlyList<LoginEvent>>.Fail(LoginHistoryCodes.InvalidRequest);
        }

        IReadOnlyList<LoginEvent> events = result.Events
            .Select(loginEvent => new LoginEvent(
                subjectId,
                loginEvent.OccurredAt,
                loginEvent.Outcome == AuditOutcome.Success,
                loginEvent.SourceAddress))
            .ToArray();
        return Result<IReadOnlyList<LoginEvent>>.Ok(events);
    }

    // Null when the database could not be read. Cancellation is not caught: it propagates to the caller.
    private async Task<AccountLoginEventReadResult?> TryReadAsync(
        Guid accountId,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        AuditOutcome? outcome,
        int skip,
        int take,
        CancellationToken cancellationToken)
    {
        try
        {
            return await reader.ReadAsync(accountId, fromUtc, toUtc, outcome, skip, take, cancellationToken);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested
            && DatabaseFailureType(error) is { } errorType)
        {
            LogUnavailable(errorType);
            return null;
        }
    }

    // The type name of the database failure behind an error, or null when the error is not one.
    private static string? DatabaseFailureType(Exception error) => error switch
    {
        DbException or TimeoutException => error.GetType().Name,
        InvalidOperationException { InnerException: DbException or TimeoutException } =>
            error.InnerException.GetType().Name,
        _ => null,
    };

    private void LogUnavailable(string errorType) =>
        logger.LogError("Login history read failed with a database error of type {ErrorType}", errorType);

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
