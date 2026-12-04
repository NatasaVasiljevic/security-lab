using Platform.Identity.Models.PasswordReset;

namespace Platform.Identity.Interfaces.PasswordReset;

public interface IPasswordResetTokenConsumption
{
    Task<PasswordResetTokenState> GetStateAsync(
        string tokenHash,
        CancellationToken cancellationToken = default);

    Task<bool> TryConsumeAsync(
        string tokenHash,
        DateTimeOffset now,
        CancellationToken cancellationToken = default);
}
