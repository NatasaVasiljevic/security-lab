// IDN-11 TIM 09
namespace Platform.Api.Modules.SessionSecurity.Rotation;

/// <summary>
/// IDN-11 (D7): retires the session of a cookie carried into a new login, so a token issued
/// before this login — possibly planted by an attacker (session fixation) — is rejected
/// afterwards. Called by the login endpoint, before the new session cookie is written.
/// </summary>
internal interface IPreviousSessionRetirement
{
    /// <summary>
    /// <c>true</c> when there was nothing to retire, or the previous session was revoked and
    /// the retirement was audited. <c>false</c> when the revocation or its audit record failed
    /// (AUD-10, fail-closed): the caller must then refuse the login instead of letting it
    /// succeed next to an unaudited revocation.
    /// </summary>
    ValueTask<bool> RetireAsync(
        string? previousToken,
        string correlationId,
        CancellationToken cancellationToken = default);
}
