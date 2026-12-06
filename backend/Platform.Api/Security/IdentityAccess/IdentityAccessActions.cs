using Platform.Api.Modules.Laboratories.Application;
using Platform.Api.Modules.LabLocalization;
using Platform.Membership.Application;
using Platform.LabVisibility.Contracts;
using Platform.Api.Security.RevisionAuthorization;
using Platform.Access.Domain.Constants;
using Platform.Prerequisites.Application;
using Platform.Identity.Services.Access;


namespace Platform.Api.Security.IdentityAccess;

/// <summary>
/// ACC-05 actions for Identity authentication and account status routes.
/// </summary>
public static class IdentityAccessActions
{
    public const string Login = "identity.login";
    public const string Logout = "identity.logout";
    public const string SessionRead = "identity.session.read";

    public const string PasswordResetRequest = "identity.password.reset.request";
    public const string PasswordResetComplete = "identity.password.reset.complete";
    public const string PasswordChange = "identity.password.change";

    /// <summary>US-15: anyone, signed in or not, gets a CSRF token (<c>GET /api/auth/csrf</c>); login needs one too.</summary>
    public const string CsrfToken = "identity.csrf.token";

    /// <summary>IDN-07: the caller lists their own active sessions (<c>GET /api/auth/sessions</c>).</summary>
    public const string SessionList = "identity.session.list";

    /// <summary>IDN-07: the caller revokes one of their own sessions (<c>DELETE /api/auth/sessions/{handle}</c>).</summary>
    public const string SessionRevoke = "identity.session.revoke";

    /// <summary>IDN-06: a fully signed-in user starts TOTP enrollment (<c>POST /api/auth/mfa/enroll</c>).</summary>
    public const string MfaEnroll = "identity.mfa.enroll";

    /// <summary>IDN-06: a fully signed-in user confirms TOTP enrollment (<c>POST /api/auth/mfa/enroll/confirm</c>).</summary>
    public const string MfaEnrollConfirm = "identity.mfa.enroll.confirm";

    /// <summary>
    /// IDN-06: the second login step (<c>POST /api/auth/mfa/verify</c>). Public like login: the caller only has an
    /// <c>MfaPending</c> session, which gives no Access subject. <c>MfaService</c> validates that session itself.
    /// </summary>
    public const string MfaVerify = "identity.mfa.verify";
    public const string BackupCodeGenerate = "identity.mfa.backup.codes.generate";
    public const string BackupCodeVerify = "identity.mfa.backup.codes.verify";
    public const string MfaEnrollRequired = "identity.mfa.enroll.required";
    public const string MfaEnrollRequiredConfirm = "identity.mfa.enroll.required.confirm";

    /// <summary>
    /// IDN-03: central catalog action (System scope, privileged). A constant, because attributes need one;
    /// it must equal <c>AccessActions.AccountStatusChange.Id</c>, otherwise policy registration fails at startup.
    /// </summary>
    public const string AccountStatusChange = "account.status.change";

    /// <summary>
    /// IDN-05: an administrator unlocks a locked account (<c>POST /api/admin/accounts/{id}/unlock</c>).
    /// This is the single action id agreed with REV-05 (#85), which registers it (System scope, privileged) with
    /// <c>RevisionActionPolicy</c>; it is not registered a second time here.
    /// </summary>
    public const string AccountUnlock = RevisionActions.UnlockAccount;

    /// <summary>
    /// Routes of the Identity module itself (a subset of <see cref="SessionBound"/>). IDN-07 promises these a stable
    /// <c>401 session_invalid</c> (cookie cleared, <c>no-store</c>) for a missing, unknown, revoked or expired session.
    /// </summary>
    public static IReadOnlySet<string> IdentityOwned { get; } =
        new HashSet<string>(StringComparer.Ordinal)
        {
            AccountStatusChange,
            AccountUnlock,
            SessionRead,
            SessionList,
            SessionRevoke,
            MfaEnroll,
            MfaEnrollConfirm,
            PasswordChange,
            BackupCodeGenerate,
        };

    /// <summary>Actions whose subject is the caller identified by the server-side session cookie.</summary>
    public static IReadOnlySet<string> SessionBound { get; } =
        new HashSet<string>(StringComparer.Ordinal)
        {
            AccountStatusChange,
            AccountUnlock,
            BackupCodeGenerate,
            CreateAccountPolicy.ActionId,
            MembershipActions.EnrollMember,
            // ACC-07: dodela, opoziv i pregled delegacija (Tim 3, review #441, tačka 1).
            DelegationActions.Grant,
            DelegationActions.Revoke,
            DelegationActions.Read,
            SessionRead,
            SessionList,
            SessionRevoke,
            MfaEnroll,
            MfaEnrollConfirm,
            PasswordChange,
            // #185: /student-view i /preview (tim 6) dobijaju subjekat iz prave sesije, ne iz razvojnog zaglavlja.
            LabVisibilityActions.Entry,
            // LAB-07: sadržaj i prevodi laboratorije.
            LabLocalizationActions.Entry,
            CatalogReadPolicy.ActionId,
            PrerequisiteActions.Add,
            PrerequisiteActions.Remove,
            PrerequisiteActions.Read,
            AccessActions.LabDraftManage.Id,
            Platform.Api.Modules.SessionSecurity.LoginHistory.LoginHistoryAccessActions.Read,
            // AUD-06 (S-14): GET /api/courses/{courseId}/audit-events; subjekat je nalog iz prave sesije.
            Platform.Access.Domain.Constants.AccessActions.AuditEventsRead.Id,
        };

    /// <summary>
    /// ACC-02 / ACC-07: radnje čiji handler čita pozivaoca iz iste sesije koju je proverio Access
    /// (IIdentityContext), pa middleware i handler ne mogu da vide dva različita identiteta.
    /// Podskup <see cref="SessionBound"/>.
    /// </summary>
    public static IReadOnlySet<string> HandlerReadsSession { get; } =
        new HashSet<string>(StringComparer.Ordinal)
        {
            MembershipActions.EnrollMember,
            DelegationActions.Grant,
            DelegationActions.Revoke,
            DelegationActions.Read,
            // AUD-06 (S-14): S-15 i SEC-04 limit čitaju pozivaoca iz iste sesije koju je Access potvrdio.
            Platform.Access.Domain.Constants.AccessActions.AuditEventsRead.Id,
            PasswordChange,
            BackupCodeGenerate,
        };
}
