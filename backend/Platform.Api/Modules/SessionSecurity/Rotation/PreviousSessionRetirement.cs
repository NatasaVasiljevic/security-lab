using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Platform.Identity.Interfaces.Sessions;
using Platform.SessionSecurity.Contracts;
using Platform.SessionSecurity.Domain;

// IDN-11 TIM 09
namespace Platform.Api.Modules.SessionSecurity.Rotation;

/// <summary>
/// IDN-11 (D7): default <see cref="IPreviousSessionRetirement"/>. Revokes the session behind
/// the previous request's cookie and audits the retirement as a <see cref="RotationTrigger.Login"/>
/// rotation (<see cref="SessionRotationCodes.Rotated"/>), so the trail reads the same whether the
/// previous cookie belonged to this user's last session or was planted by an attacker.
/// </summary>
internal sealed class PreviousSessionRetirement(
    ISessionStore sessionStore,
    ISessionSecurityAuditWriter auditWriter,
    TimeProvider timeProvider,
    ILogger<PreviousSessionRetirement> logger) : IPreviousSessionRetirement
{
    public async ValueTask<bool> RetireAsync(
        string? previousToken,
        string correlationId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(previousToken))
        {
            return true;
        }

        Platform.Identity.Entities.Session? retired;
        try
        {
            retired = await sessionStore.RevokeByTokenAsync(previousToken, cancellationToken);
        }
        catch (Exception exception) when (exception is DbException or DbUpdateException)
        {
            // AUD-03: never log the token.
            logger.LogError(exception, "Could not retire the previous session on login.");
            return false;
        }

        if (retired is null)
        {
            // Unknown, expired or already revoked (also the signature of a planted token):
            // nothing to audit, nothing left that could still be used.
            return true;
        }

        var entry = new SessionSecurityAuditEntry(
            SessionSecurityAuditEvents.SessionRotated,
            retired.UserId.ToString("D"),
            RotationTrigger.Login,
            SessionRotationCodes.Rotated,
            timeProvider.GetUtcNow(),
            correlationId);

        try
        {
            return await auditWriter.TryWriteAsync(entry, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return false;
        }
    }
}
