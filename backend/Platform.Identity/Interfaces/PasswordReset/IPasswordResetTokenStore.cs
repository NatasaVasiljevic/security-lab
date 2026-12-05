using Platform.Identity.Models.PasswordReset;

namespace Platform.Identity.Interfaces.PasswordReset;

public interface IPasswordResetTokenStore
{
    Task<bool> TrySaveAsync(
        PasswordResetToken token,
        CancellationToken cancellationToken = default);
}