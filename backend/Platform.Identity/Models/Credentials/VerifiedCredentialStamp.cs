using System.Security.Cryptography;
using System.Text;

namespace Platform.Identity.Models.Credentials;

/// <summary>
/// IDN-04, #524: proof of WHICH password hash a login verified. <c>CredentialVerifier</c> builds it from the record
/// it verified the password against; the session store compares it with the account row it has locked, so a password
/// change or reset that committed in between makes the stamp stale and no session is created (TOCTOU).
/// Only a digest of the account id and the hash is kept. The stamp is internal to Identity: it is never part of an
/// API model, a log line or an audit event, and <see cref="ToString"/> prints nothing about it.
/// </summary>
public sealed class VerifiedCredentialStamp
{
    private readonly byte[] digest;

    private VerifiedCredentialStamp(Guid accountId, byte[] digest)
    {
        AccountId = accountId;
        this.digest = digest;
    }

    public Guid AccountId { get; }

    /// <summary>Builds the stamp from the hash the password was verified against; never from a later read.</summary>
    public static VerifiedCredentialStamp From(Guid accountId, string passwordHash) =>
        new(accountId, Digest(accountId, passwordHash));

    /// <summary>
    /// True only for the same account and the same password hash. A missing hash (an account without a password)
    /// never matches.
    /// </summary>
    public bool Matches(Guid accountId, string? currentPasswordHash) =>
        accountId == AccountId
        && currentPasswordHash is not null
        && CryptographicOperations.FixedTimeEquals(digest, Digest(accountId, currentPasswordHash));

    public override string ToString() => nameof(VerifiedCredentialStamp);

    private static byte[] Digest(Guid accountId, string passwordHash) =>
        SHA256.HashData(Encoding.UTF8.GetBytes($"{accountId:N}:{passwordHash}"));
}
