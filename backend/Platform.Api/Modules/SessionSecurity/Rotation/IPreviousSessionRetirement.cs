// IDN-11 TIM 09
namespace Platform.Api.Modules.SessionSecurity.Rotation;

/// <summary>
/// IDN-11 (D7): retires the session of a cookie carried into a new login, so a token issued
/// before this login, possibly planted by an attacker (session fixation), is rejected afterwards.
/// Called by the login endpoint after the credentials were verified and before the new session
/// cookie is written.
/// </summary>
internal interface IPreviousSessionRetirement
{
    /// <summary>
    /// Revokes the session of <paramref name="previousToken"/> and audits it as a
    /// <c>session.rotated</c> event with the trigger <c>login</c> on the account of
    /// <paramref name="userId"/>, the user who just logged in. On failure (AUD-10, fail-closed)
    /// the new login session of <paramref name="newToken"/> is revoked too, and the caller must
    /// refuse the login. Its own failures are reported as a result (#323).
    /// </summary>
    ValueTask<SessionRetirementResult> RetireAsync(
        string? previousToken,
        string newToken,
        Guid userId,
        string correlationId,
        CancellationToken cancellationToken = default);
}
