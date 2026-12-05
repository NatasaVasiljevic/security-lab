using Microsoft.Extensions.Options;
using Platform.Identity.Interfaces.Credentials;
using Platform.Identity.Models.Credentials;
using Platform.Identity.Options.Login;

namespace Platform.Identity.Services.Credentials;

public sealed class CredentialVerifier(
    ICredentialStore store,
    IPasswordHasher hasher,
    IOptions<IdentityLockoutOptions> lockout,
    TimeProvider clock) : ICredentialVerifier
{
    public const int MaxEmailLength = 320;
    public const int MaxPasswordLength = 128;

    /// <summary>Accounts must be stored with this form of the e-mail (also when seeded).</summary>
    public static string NormalizeEmail(string email) => email.Trim().ToLowerInvariant();

    public async Task<CredentialResult> VerifyAsync(string email, string password, CancellationToken ct = default)
    {
        var normalizedEmail = NormalizeEmail(email);
        var options = lockout.Value;
        var lockoutSpan = TimeSpan.FromMinutes(options.LockoutMinutes);

        // IDN-05: the attempt is charged before the slow hash. A check made first would let every parallel
        // request pass it, and an abandoned request would be a free guess. A failure stays charged; a success clears it.
        var now = clock.GetUtcNow();
        var charged = await store.ReserveAttemptAsync(normalizedEmail, options.MaxFailedAccessAttempts, now, now + lockoutSpan, ct);
        var record = await store.FindByEmailAsync(normalizedEmail, ct);
        // An admin unlock can clear lockout_end between these reads; an attempt that was not charged never counts.
        var wasLocked = record is not null && (!charged || record.LockoutEnd > now);

        // Verify runs even when the account is unknown or locked, so timing does not reveal which e-mails exist.
        var passwordMatches = hasher.Verify(password, record?.PasswordHash);

        now = clock.GetUtcNow();

        // The account may have locked during the hash, so the store decides whether this login still counts.
        // It also refuses when the password changed during the hash (#524): it clears only for the hash verified here.
        // The stamp is built from the very hash the password was verified against (#524), never from a later read.
        if (record is { PasswordHash: { } verifiedHash } && passwordMatches && !wasLocked
            && await store.TryClearFailuresAsync(record.AccountId, verifiedHash, now, ct))
            return new CredentialResult(
                true, record.Role, record.AccountId, record.Status,
                CredentialStamp: VerifiedCredentialStamp.From(record.AccountId, verifiedHash));

        // Unknown e-mails and locked accounts run the same statements and change nothing, so timing stays equal.
        var lockoutEnd = await store.LockIfLimitReachedAsync(
            normalizedEmail, options.MaxFailedAccessAttempts, now, now + lockoutSpan, ct);

        return record is not null && (wasLocked || lockoutEnd > now)
            ? CredentialResult.LockedOut(record.AccountId)
            : CredentialResult.Invalid;
    }
}
