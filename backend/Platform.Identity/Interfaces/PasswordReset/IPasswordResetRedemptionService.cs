using Platform.Identity.Models.PasswordReset;

namespace Platform.Identity.Interfaces.PasswordReset;

public interface IPasswordResetRedemptionService
{
    Task<PasswordResetRedemptionResult> RedeemAsync(
        string token,
        CancellationToken cancellationToken = default);
}
