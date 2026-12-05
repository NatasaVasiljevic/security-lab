namespace Platform.Identity.Enums.PasswordReset;

public enum PasswordResetLinkDeliveryOutcome
{
    Failed = 0,
    InvalidRequest = 1,
    InvalidConfiguration = 2,
    RecipientUnavailable = 3,
    TokenExpired = 4,
    DeliveryFailed = 5,
    TimedOut = 6,
    Delivered = 7
}
