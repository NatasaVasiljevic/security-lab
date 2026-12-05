using Platform.Identity.Models.PasswordReset;

namespace Platform.Identity.Interfaces.PasswordReset;

public interface IPasswordResetCompletionService
{
    Task<PasswordResetCompletionResult> CompleteAsync(
        string token,
        string newPassword,
        CancellationToken cancellationToken = default);
}
