namespace Platform.Identity.Enums.PasswordReset;

public enum PasswordResetMailDeliveryOutcome
{
    Failed = 0,
    InvalidConfiguration = 1,
    InvalidMessage = 2,
    TimedOut = 3,
    Delivered = 4
}
