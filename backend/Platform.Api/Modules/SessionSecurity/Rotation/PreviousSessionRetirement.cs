using Platform.Identity.Interfaces.Sessions;
using Platform.SessionSecurity.Contracts;
using Platform.SessionSecurity.Domain;

// IDN-11 TIM 09
namespace Platform.Api.Modules.SessionSecurity.Rotation;

/// <summary>
/// IDN-11 (D7): default <see cref="IPreviousSessionRetirement"/>. Revokes the session behind the
/// cookie the browser brought to the login and audits it as a <see cref="RotationTrigger.Login"/>
/// rotation of the account that logged in, whoever owned the old session: a planted cookie of
/// another account is revoked as well. The audit entry has no token, hash or handle (AUD-03).
/// </summary>
/// <remarks>
/// #323: failures of this class are results. A database error of the Identity store goes to
/// the host, which answers <c>500</c>; the new token has not been written to a cookie yet, so it
/// never reaches the client (fail-closed).
/// </remarks>
internal sealed class PreviousSessionRetirement(
    ISessionStore sessionStore,
    ISessionSecurityAuditWriter auditWriter,
    TimeProvider timeProvider,
    ILogger<PreviousSessionRetirement> logger) : IPreviousSessionRetirement
{
    public async ValueTask<SessionRetirementResult> RetireAsync(
        string? previousToken,
        string newToken,
        Guid userId,
        string correlationId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(newToken))
        {
            return SessionRetirementResult.Failed(SessionRetirementCodes.InvalidRequest);
        }

        if (userId == Guid.Empty || string.IsNullOrWhiteSpace(correlationId))
        {
            return await RevokeNewSessionAsync(newToken, SessionRetirementCodes.InvalidRequest);
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return await RevokeNewSessionAsync(newToken, SessionRetirementCodes.Cancelled);
        }

        if (string.IsNullOrWhiteSpace(previousToken) || previousToken == newToken)
        {
            return SessionRetirementResult.NothingToRetire;
        }

        // Null for an unknown, expired or already revoked token: nothing usable is left to audit.
        var retired = await sessionStore.RevokeByTokenAsync(previousToken, cancellationToken);
        if (retired is null)
        {
            return SessionRetirementResult.NothingToRetire;
        }

        var entry = new SessionSecurityAuditEntry(
            SessionSecurityAuditEvents.SessionRotated,
            userId.ToString("D"),
            RotationTrigger.Login,
            SessionRotationCodes.Rotated,
            timeProvider.GetUtcNow(),
            correlationId);

        if (await auditWriter.TryWriteAsync(entry, cancellationToken))
        {
            return SessionRetirementResult.Retired;
        }

        // AUD-03: the message names no token, hash or handle.
        logger.LogError("The previous session was revoked on login, but the rotation was not audited; the login is refused.");
        return await RevokeNewSessionAsync(newToken, SessionRetirementCodes.AuditFailed);
    }

    // AUD-10: a login whose retirement was not audited must not leave a usable session behind.
    // Independent of the caller's cancellation, so a cancelled request cannot skip the cleanup.
    private async ValueTask<SessionRetirementResult> RevokeNewSessionAsync(string newToken, string code)
    {
        await sessionStore.RevokeByTokenAsync(newToken, CancellationToken.None);
        return SessionRetirementResult.Failed(code);
    }
}
