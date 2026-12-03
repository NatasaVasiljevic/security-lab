using Microsoft.AspNetCore.Http;
using Platform.SessionSecurity.Domain;

// IDN-11 TIM 09
namespace Platform.Api.Modules.SessionSecurity.Rotation;

/// <summary>
/// IDN-11: rotates the session bound to the current request after its privilege level changes,
/// and updates the response cookie accordingly. Intended for triggers where an existing session
/// is elevated without a new login: re-authentication before a sensitive change (IDN-18,
/// <see cref="RotationTrigger.ReauthenticatedForSensitiveChange"/>) and a role change that
/// affects the current session (<see cref="RotationTrigger.RoleChanged"/>).
/// </summary>
/// <remarks>
/// The hook trusts its caller: the caller must have checked the re-authentication or the role
/// change before calling it. It refuses an <c>MfaPending</c> session and the
/// <see cref="RotationTrigger.MfaCompleted"/> and <see cref="RotationTrigger.Login"/> triggers, so it
/// cannot be used to skip the second factor. MFA completion (IDN-06) does not go through this hook:
/// <c>MfaService.VerifyAsync</c> replaces the <c>MfaPending</c> session with a new <c>Active</c> one
/// itself, together with the TOTP step and the MFA audit. Login goes through
/// <see cref="IPreviousSessionRetirement"/>.
/// </remarks>
internal interface ISessionPrivilegeChangeRotation
{
    ValueTask<PrivilegeRotationResult> RotateCurrentSessionAsync(
        HttpContext httpContext,
        RotationTrigger trigger,
        SessionPrivilegeLevel newLevel,
        CancellationToken cancellationToken = default);
}
