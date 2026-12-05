using Platform.Identity.Enums.Mfa;
using Platform.Identity.Models.Sessions;

namespace Platform.Identity.Interfaces.Mfa;

public interface IMfaService
{
    /// <summary>
    /// US-17 with the IDN-06 step-up (#252): <paramref name="password"/> must be the current password of the
    /// session's account. A wrong password or a locked account is <c>Unauthorized</c> and stores nothing.
    /// </summary>
    Task<(MfaOutcome Outcome, string? Uri)> EnrollAsync(
        string? rawToken,
        string? password,
        string correlationId,
        CancellationToken ct);

    Task<(MfaOutcome Outcome, string? Uri)> EnrollRequiredAsync(
        string? rawToken,
        string correlationId,
        CancellationToken ct);

    /// <summary>
    /// US-17: enables MFA and rotates the session (IDN-11) in one transaction. On success <c>Session</c> is the
    /// session that replaced the one of <paramref name="rawToken"/>, for the cookie. On every other outcome it is null
    /// and nothing was changed: MFA stays off, the pending enrollment and the old session stay as they were.
    /// </summary>
    Task<(MfaOutcome Outcome, RotatedSession? Session)> ConfirmEnrollAsync(
        string? rawToken,
        string? code,
        string correlationId,
        CancellationToken ct);

    Task<MfaOutcome> ConfirmEnrollRequiredAsync(
        string? rawToken,
        string? code,
        string correlationId,
        CancellationToken ct);

    /// <summary>
    /// US-18: on success the <c>MfaPending</c> session of <paramref name="rawToken"/> is revoked and
    /// <c>Session</c> is the new <c>Active</c> session for the cookie (IDN-11). On every other outcome it is null.
    /// </summary>
    Task<(MfaOutcome Outcome, IssuedSession? Session)> VerifyAsync(
        string? rawToken,
        string? code,
        string correlationId,
        CancellationToken ct);
}