using Platform.Identity.Models.Credentials;

namespace Platform.Identity.Interfaces.Credentials;

/// <summary>Finds the data needed for a login check. The e-mail passed in is already normalized.</summary>
public interface ICredentialStore
{
    Task<CredentialRecord?> FindByEmailAsync(string normalizedEmail, CancellationToken ct = default);

    /// <summary>
    /// IDN-05: charges one attempt before the password is checked, so parallel requests cannot all pass.
    /// An attempt that finds <paramref name="maxAttempts"/> already charged sets <paramref name="lockoutEnd"/>
    /// and restarts the counter. A locked account or an unknown e-mail changes nothing.
    /// </summary>
    /// <returns>
    /// True only when the attempt was charged. False when it was not: the e-mail is unknown, the account was locked,
    /// or the attempt found the limit reached and only set the lockout. The password result of an attempt that was
    /// not charged must never be used, even if a later read shows the account unlocked (administrator unlock).
    /// </returns>
    Task<bool> ReserveAttemptAsync(
        string normalizedEmail, int maxAttempts, DateTimeOffset now, DateTimeOffset lockoutEnd, CancellationToken ct = default);

    /// <summary>
    /// IDN-05: finishes a failed attempt. Sets <paramref name="lockoutEnd"/> and restarts the counter when
    /// <paramref name="maxAttempts"/> are charged. A locked account or an unknown e-mail changes nothing.
    /// </summary>
    /// <returns>The lockout end stored after the update, null when there is none.</returns>
    Task<DateTimeOffset?> LockIfLimitReachedAsync(
        string normalizedEmail, int maxAttempts, DateTimeOffset now, DateTimeOffset lockoutEnd, CancellationToken ct = default);

    /// <summary>
    /// IDN-05: finishes a correct password. Resets the counter only while the account still has
    /// <paramref name="verifiedPasswordHash"/>, the hash the password was verified against, and is not locked by now.
    /// </summary>
    /// <returns>
    /// False when the account is locked by now, or when the password hash changed since it was verified (#524: a
    /// password change or reset committed during the check), so the login must be refused.
    /// </returns>
    Task<bool> TryClearFailuresAsync(
        Guid accountId, string verifiedPasswordHash, DateTimeOffset now, CancellationToken ct = default);
}
