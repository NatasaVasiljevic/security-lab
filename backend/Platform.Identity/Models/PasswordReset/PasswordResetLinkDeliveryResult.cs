using Platform.Identity.Enums.PasswordReset;

namespace Platform.Identity.Models.PasswordReset;

public sealed record PasswordResetLinkDeliveryResult(
    PasswordResetLinkDeliveryOutcome Outcome)
{
    public bool IsSuccessful =>
        Outcome == PasswordResetLinkDeliveryOutcome.Delivered;

    public static PasswordResetLinkDeliveryResult Failed() =>
        new(PasswordResetLinkDeliveryOutcome.Failed);

    public static PasswordResetLinkDeliveryResult InvalidRequest() =>
        new(PasswordResetLinkDeliveryOutcome.InvalidRequest);

    public static PasswordResetLinkDeliveryResult InvalidConfiguration() =>
        new(PasswordResetLinkDeliveryOutcome.InvalidConfiguration);

    public static PasswordResetLinkDeliveryResult RecipientUnavailable() =>
        new(PasswordResetLinkDeliveryOutcome.RecipientUnavailable);

    public static PasswordResetLinkDeliveryResult TokenExpired() =>
        new(PasswordResetLinkDeliveryOutcome.TokenExpired);

    public static PasswordResetLinkDeliveryResult DeliveryFailed() =>
        new(PasswordResetLinkDeliveryOutcome.DeliveryFailed);

    public static PasswordResetLinkDeliveryResult TimedOut() =>
        new(PasswordResetLinkDeliveryOutcome.TimedOut);

    public static PasswordResetLinkDeliveryResult Delivered() =>
        new(PasswordResetLinkDeliveryOutcome.Delivered);
}
