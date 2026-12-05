using Platform.Identity.Models.Credentials;

namespace Platform.Identity.Interfaces.Credentials;

/// <summary>
/// Persists a password change against the account store
/// used by the authentication system.
/// </summary>
public interface IPasswordChangeStore
{
    /// <summary>
    /// Verifies the current password while holding the account lock
    /// and atomically updates the password hash, invalidates unused
    /// password reset tokens and revokes existing sessions.
    ///
    /// The account must exist and remain active.
    /// Success is returned only after the transaction commits.
    /// </summary>
    Task<PasswordChangeOutcome> TryChangeAsync(
        Guid authenticatedUserId,
        string currentPassword,
        string newPassword,
        CancellationToken cancellationToken = default);
}
