namespace Platform.Identity.Interfaces.PasswordReset;

public interface IPasswordResetCompletionStore
{
    /// <summary>
    /// Atomically consumes a valid password reset token,
    /// replaces the account password hash, invalidates other
    /// unused reset tokens and revokes existing sessions.
    /// Returns true only after the transaction commits.
    /// Returns false when the reset is rejected.
    /// </summary>
    Task<bool> TryCompleteAsync(
        string tokenHash,
        string newPassword,
        CancellationToken cancellationToken = default);
}
