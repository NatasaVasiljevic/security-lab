namespace Platform.Identity.Enums.Mfa;

public enum MfaOutcome
{
    Success,
    InvalidRequest,
    Unauthorized,
    AlreadyEnabled,
    EnrollmentPending,
    InvalidCode,
    Unavailable,

    /// <summary>
    /// IDN-11: the code was right, but the session could not be rotated in the same transaction, so nothing
    /// was changed: MFA is off and the old session is still valid. The caller answers <c>503 mfa_unavailable</c> and
    /// keeps the cookie, so the client can retry.
    /// </summary>
    SessionRotationFailed
}