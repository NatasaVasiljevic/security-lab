using Platform.Access.Composition;
using Platform.Access.Contracts;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;

namespace Platform.Api.Security.IdentityAccess;

public static class IdentityAuthenticationAccessRegistration
{
    /// <summary>Register authentication actions and policies before AddAccessControl().</summary>
    public static IServiceCollection AddIdentityAuthenticationAccess(this IServiceCollection services) =>
        services
            .AddAccessAction<PublicAuthenticationPolicy>(
                new ActionDefinition(IdentityAccessActions.Login, ActionScope.Public, null, false))
            .AddAccessAction<PasswordResetAccessPolicy>(
                new ActionDefinition(
                    IdentityAccessActions.PasswordResetRequest,
                    ActionScope.Public,
                    default,
                    false))
            .AddAccessAction<PasswordResetAccessPolicy>(
                new ActionDefinition(IdentityAccessActions.PasswordResetComplete, ActionScope.Public, default, false))
            .AddAccessAction<PasswordChangeAccessPolicy>(
                new ActionDefinition(IdentityAccessActions.PasswordChange, ActionScope.Authenticated, default, false))
            .AddAccessAction<PublicAuthenticationPolicy>(
                new ActionDefinition(IdentityAccessActions.Logout, ActionScope.Public, null, false))
            .AddAccessAction<CsrfTokenPolicy>(
                new ActionDefinition(IdentityAccessActions.CsrfToken, ActionScope.Public, null, false))
            .AddAccessAction<SessionReadPolicy>(
                new ActionDefinition(IdentityAccessActions.SessionRead, ActionScope.Authenticated, null, false))
            // IDN-06: enrollment needs a fully authenticated (Active) session; verification is the second login step.
            .AddAccessAction<MfaEnrollmentPolicy>(
                new ActionDefinition(IdentityAccessActions.MfaEnroll, ActionScope.Authenticated, null, false))
            .AddAccessAction<MfaEnrollmentPolicy>(new ActionDefinition(IdentityAccessActions.MfaEnrollConfirm, ActionScope.Authenticated, null, false))
            .AddAccessAction<BackupCodeAccessPolicy>(new ActionDefinition(IdentityAccessActions.BackupCodeGenerate, ActionScope.Authenticated, default, false))
            .AddAccessAction<BackupCodeAccessPolicy>(
                new ActionDefinition(
                    IdentityAccessActions.BackupCodeVerify,
                    ActionScope.Public,
                    default,
                    false))
            .AddAccessAction<MfaVerificationPolicy>(
                new ActionDefinition(IdentityAccessActions.MfaVerify, ActionScope.Public, null, false))
            // US-19: MFA that a role requires. Public like MfaVerify: a MfaPending session gives no subject.
            .AddAccessAction<MfaRequiredEnrollmentPolicy>(
                new ActionDefinition(IdentityAccessActions.MfaEnrollRequired, ActionScope.Public, null, false))
            .AddAccessAction<MfaRequiredEnrollmentPolicy>(
                new ActionDefinition(IdentityAccessActions.MfaEnrollRequiredConfirm, ActionScope.Public, null, false));
}

/// <summary>
/// Login checks credentials in Identity. Logout is idempotent even without a valid session;
/// its handler can revoke only the session identified by the supplied cookie.
/// </summary>
public sealed class PublicAuthenticationPolicy : IAccessPolicy
{
    public string Id => "identity.public-authentication";
    public string Version => "v1";

    public ValueTask<bool> EvaluateAsync(AccessRequest request, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(request.Resource is null &&
            request.Action is IdentityAccessActions.Login or IdentityAccessActions.Logout);
}

/// <summary>US-15: the CSRF token is public. It is useless without the paired cookie, which only our origin can read.</summary>
public sealed class CsrfTokenPolicy : IAccessPolicy
{
    public string Id => IdentityAccessActions.CsrfToken;
    public string Version => "v1";

    public ValueTask<bool> EvaluateAsync(AccessRequest request, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(request.Action == IdentityAccessActions.CsrfToken && request.Resource is null);
}

public sealed class SessionReadPolicy : IAccessPolicy
{
    public string Id => IdentityAccessActions.SessionRead;
    public string Version => "v1";

    public ValueTask<bool> EvaluateAsync(AccessRequest request, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(request.Action == IdentityAccessActions.SessionRead && request.Resource is null &&
            request.Subject is { State: AccountState.Active } &&
            Guid.TryParse(request.Subject.Id, out var userId) && userId != Guid.Empty);
}

/// <summary>
/// IDN-06: only an active, fully signed-in account may start or confirm its own TOTP enrollment. A <c>MfaPending</c>
/// session gives no subject (<see cref="IdentitySessionSubjectProvider"/>), so it is refused here as well.
/// </summary>
public sealed class MfaEnrollmentPolicy : IAccessPolicy
{
    public string Id => "identity.mfa.enrollment";
    public string Version => "v1";

    public ValueTask<bool> EvaluateAsync(AccessRequest request, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(
            request.Action is IdentityAccessActions.MfaEnroll or IdentityAccessActions.MfaEnrollConfirm &&
            request.Resource is null &&
            request.Subject is { State: AccountState.Active } &&
            Guid.TryParse(request.Subject.Id, out var userId) && userId != Guid.Empty);
}

/// <summary>
/// IDN-06 / US-19: enrollment that a role with required MFA must complete before anything else. Like <c>MfaVerify</c> it
/// has no Access subject (a <c>MfaPending</c> session gives none). This policy only admits the action; the real checks
/// (session is <c>MfaPending</c>, the role requires MFA, MFA is not enabled yet) are done by <c>MfaService</c>.
/// </summary>
public sealed class MfaRequiredEnrollmentPolicy : IAccessPolicy
{
    public string Id => "identity.mfa.enrollment.required";
    public string Version => "v1";

    public ValueTask<bool> EvaluateAsync(AccessRequest request, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(
            request.Action is IdentityAccessActions.MfaEnrollRequired or IdentityAccessActions.MfaEnrollRequiredConfirm &&
            request.Resource is null);
}

/// <summary>
/// IDN-06: the TOTP check after the password. Like login it has no Access subject; <c>MfaService.VerifyAsync</c>
/// accepts only an unexpired <c>MfaPending</c> session from the cookie and changes nothing else.
/// This policy only admits the action and is not a defence of its own. The route is protected by
/// <c>SessionCheckMiddleware</c> (no <c>[AllowAnonymous]</c>, so a missing, revoked or expired session gets 401) and by
/// <c>MfaService</c> (only a <c>MfaPending</c> session, per-account MFA lockout, each TOTP step accepted once).
/// </summary>
public sealed class MfaVerificationPolicy : IAccessPolicy
{
    public string Id => "identity.mfa.verification";
    public string Version => "v1";

    public ValueTask<bool> EvaluateAsync(AccessRequest request, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(request.Action == IdentityAccessActions.MfaVerify && request.Resource is null);
}
