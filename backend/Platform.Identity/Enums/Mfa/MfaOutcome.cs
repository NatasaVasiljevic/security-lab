namespace Platform.Identity.Enums.Mfa;

public enum MfaOutcome
{
    Success,
    InvalidRequest,

    /// <summary>
    /// The session is valid, but the request is refused: a wrong step-up password, or an account that may not
    /// use the required enrollment. The caller answers <c>401 invalid_mfa</c> and keeps the cookie.
    /// </summary>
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
    SessionRotationFailed,

    /// <summary>
    /// IDN-07: the session itself is no longer usable (no token, not found, revoked, expired, or its account blocked
    /// before the session lock in the transaction). Nothing was changed. The caller answers like the session check
    /// middleware: <c>401 session_invalid</c> and the session cookie is removed. The answer says only that the
    /// caller's own session is invalid, nothing about MFA state, the password or the role.
    /// </summary>
    SessionInvalid
}
