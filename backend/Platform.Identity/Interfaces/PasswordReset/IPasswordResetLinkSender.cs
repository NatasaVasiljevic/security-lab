using Platform.Identity.Models.PasswordReset;

namespace Platform.Identity.Interfaces.PasswordReset;

public interface IPasswordResetLinkSender
{
    Task<PasswordResetLinkDeliveryResult> SendAsync(
        Guid accountId,
        string rawToken,
        DateTimeOffset expiresAt,
        CancellationToken cancellationToken = default);
}
