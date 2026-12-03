namespace Platform.Identity.Enums.Mfa;

public enum MfaOutcome
{
    Success,
    InvalidRequest,
    Unauthorized,
    AlreadyEnabled,
    EnrollmentPending,
    InvalidCode,
    Unavailable
}