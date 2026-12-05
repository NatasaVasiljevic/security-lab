namespace Platform.Identity.Interfaces.PasswordReset;

public interface IPasswordResetAccountReader
{
    Task<Guid> FindActiveAccountIdAsync(
        string normalizedEmail,
        CancellationToken cancellationToken = default);
}
