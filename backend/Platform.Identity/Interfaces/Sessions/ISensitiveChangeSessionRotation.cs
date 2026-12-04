using System.Data.Common;
using Platform.Identity.Models.Sessions;

namespace Platform.Identity.Interfaces.Sessions;

/// <summary>
/// IDN-06 / IDN-11: port to the session rotation after a sensitive change confirmed by re-authentication
/// (trigger <c>reauth_for_sensitive_change</c>). The rotation and its <c>session.rotated</c> record run in the
/// caller's open transaction, so the caller commits its own change and the rotation together or neither.
/// Implemented by the SessionSecurity module (Team 09); Identity knows only this interface.
/// </summary>
public interface ISensitiveChangeSessionRotation
{
    /// <summary>
    /// Replaces the session of <paramref name="rawToken"/> with a new one inside <paramref name="transaction"/>.
    /// Nothing is committed here: the caller commits <paramref name="transaction"/> only when a session is returned.
    /// Null means the rotation was refused or not audited; the caller must then roll back, which also undoes
    /// everything the rotation wrote, so the old session stays exactly as it was.
    /// </summary>
    Task<RotatedSession?> RotateInTransactionAsync(
        string rawToken,
        Guid userId,
        string correlationId,
        DbTransaction transaction,
        CancellationToken ct);
}
