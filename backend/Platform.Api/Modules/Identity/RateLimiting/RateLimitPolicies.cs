namespace Platform.Api.Modules.Identity.RateLimiting;

/// <summary>
/// Imena politika za ograničenje broja pokušaja (IDN-05, SEC-04).
/// Endpoint za prijavu (IDN-02) i reset lozinke (IDN-04) se samo označe:
/// kontroler: <c>[EnableRateLimiting(RateLimitPolicies.Login)]</c> na akciji;
/// minimal API: <c>.RequireRateLimiting(RateLimitPolicies.Login)</c>.
/// </summary>
public static class RateLimitPolicies
{
    public const string Login = "identity-login";
    public const string PasswordReset = "identity-password-reset";
    public const string PasswordChange = "identity-password-change";

    /// <summary>IDN-03 / SEC-04: <c>PUT /api/admin/accounts/{id}/status</c>.</summary>
    public const string AccountStatusChange = "identity-account-status-change";

    /// <summary>IDN-01 / SEC-04: <c>POST /api/admin/accounts</c>.</summary>
    public const string AccountCreate = "identity-account-create";

    /// <summary>
    /// IDN-05 / SEC-04 (#270): routes that accept a TOTP code, <c>POST /api/auth/mfa/verify</c>,
    /// <c>/mfa/enroll/confirm</c> and <c>/mfa/enroll/required/confirm</c>. One counter per client for all three.
    /// </summary>
    public const string MfaVerify = "identity-mfa-verify";
    public const string BackupCodeGenerate = "identity-backup-code-generate";
}
