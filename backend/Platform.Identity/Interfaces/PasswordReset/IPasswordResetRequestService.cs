using Platform.Identity.Models.PasswordReset;

namespace Platform.Identity.Interfaces.PasswordReset;

public interface IPasswordResetRequestService
{
    Task<PasswordResetRequestResult> RequestAsync(
        string email,
        CancellationToken cancellationToken = default);
}
