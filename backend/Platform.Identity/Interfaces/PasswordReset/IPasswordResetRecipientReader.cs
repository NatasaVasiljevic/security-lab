using Platform.Identity.Models.PasswordReset;

namespace Platform.Identity.Interfaces.PasswordReset;

public interface IPasswordResetRecipientReader
{
    Task<PasswordResetRecipient> FindActiveRecipientAsync(
        Guid accountId,
        CancellationToken cancellationToken = default);
}
