// IDN-22 TIM 09
namespace Platform.Api.Modules.SessionSecurity.LoginHistory;

/// <summary>
/// IDN-22 / ACC-05: Access actions of the personal login history. A constant, because
/// <c>RequireAccess</c> needs one.
/// </summary>
public static class LoginHistoryAccessActions
{
    /// <summary>
    /// The caller reads their own login history (<c>GET /api/auth/login-history</c>). Authenticated scope,
    /// no resource; the subject comes from the server-side session (SEC-01). The Access catalog accepts only
    /// lower-case letters and digits between dots, so the agreed name <c>identity.login_history.read</c> (D10)
    /// is written without the underscore.
    /// </summary>
    public const string Read = "identity.loginhistory.read";
}
