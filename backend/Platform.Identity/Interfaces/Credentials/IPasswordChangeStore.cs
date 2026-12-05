using Platform.Identity.Models.Credentials;

namespace Platform.Identity.Interfaces.Credentials;

/// <summary>
/// Persists an authenticated password change after
/// revalidating the initiating session.
/// </summary>
public interface IPasswordChangeStore
{
    /// <summary>
    /// Revalidates the initiating session and verifies
    /// the current password while holding database locks.
    ///
    /// Atomically updates the password hash, invalidates
    /// unused reset tokens and revokes existing sessions.
    ///
    /// Success is returned only after the transaction commits.
    /// </summary>
    Task<PasswordChangeOutcome> TryChangeForSessionAsync(
        Guid authenticatedUserId,
        Guid sessionHandle,
        string currentPassword,
        string newPassword,
        CancellationToken cancellationToken = default);
}