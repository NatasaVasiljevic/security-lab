using Platform.Identity.Enums.PasswordReset;

namespace Platform.Identity.Models.PasswordReset;

public sealed record PasswordResetMailDeliveryResult(
    PasswordResetMailDeliveryOutcome Outcome)
{
    public bool IsSuccessful =>
        Outcome == PasswordResetMailDeliveryOutcome.Delivered;

    public static PasswordResetMailDeliveryResult Failed() =>
        new(PasswordResetMailDeliveryOutcome.Failed);

    public static PasswordResetMailDeliveryResult InvalidConfiguration() =>
        new(PasswordResetMailDeliveryOutcome.InvalidConfiguration);

    public static PasswordResetMailDeliveryResult InvalidMessage() =>
        new(PasswordResetMailDeliveryOutcome.InvalidMessage);

    public static PasswordResetMailDeliveryResult TimedOut() =>
        new(PasswordResetMailDeliveryOutcome.TimedOut);

    public static PasswordResetMailDeliveryResult Delivered() =>
        new(PasswordResetMailDeliveryOutcome.Delivered);
}