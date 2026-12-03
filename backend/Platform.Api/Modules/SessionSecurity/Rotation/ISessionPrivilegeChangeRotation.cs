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
/// MFA completion (IDN-06) does not go through this hook: as of the 2026-11-26 fix in
/// <c>MfaService.VerifyAsync</c>, the Identity module replaces the <c>MfaPending</c> session
/// with a new <c>Active</c> one itself, outside Platform.SessionSecurity. This hook stays
/// available for the triggers above and for MFA if that design changes.
/// </remarks>
internal interface ISessionPrivilegeChangeRotation
{
    ValueTask<PrivilegeRotationResult> RotateCurrentSessionAsync(
        HttpContext httpContext,
        RotationTrigger trigger,
        SessionPrivilegeLevel newLevel,
        CancellationToken cancellationToken = default);
}
