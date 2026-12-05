using Platform.Identity.Models.Credentials;

namespace Platform.Identity.Interfaces.Credentials;

public interface IPasswordChangeService
{
    Task<PasswordChangeResult> ChangePasswordForSessionAsync(
        Guid authenticatedUserId,
        Guid sessionHandle,
        string currentPassword,
        string newPassword,
        CancellationToken cancellationToken = default);
}