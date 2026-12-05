using System.Data.Common;
using Platform.Identity.Models.Sessions;

namespace Platform.Identity.Interfaces.Sessions;

/// <summary>
/// IDN-11 / IDN-18 (#485): what a sensitive change confirmed by re-authentication (turning MFA on, IDN-06) needs
/// from the session rotation. Identity defines the port, the SessionSecurity module (Team 09) implements it.
/// The session of <c>rawToken</c> gets a new token inside the caller's open transaction on the request's
/// PlatformIdentityDbContext: the token replacement and its <c>session.rotated</c> record are committed or rolled
/// back together with the caller's change.
/// Returns the new session, or null when the rotation was refused (an invalid argument, a session that is not an
/// <c>Active</c> session of <c>userId</c>, a transaction that is not the context's current one, or a failed audit
/// record). The caller then must not commit. A database error is not intercepted (#323).
/// </summary>
public interface ISensitiveChangeSessionRotation
{
    Task<RotatedSession?> RotateInTransactionAsync(
        string rawToken,
        Guid userId,
        string correlationId,
        DbTransaction transaction,
        CancellationToken ct);
}
