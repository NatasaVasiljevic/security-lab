using Platform.Identity.Models;
using Platform.Identity.Models.Mfa;

namespace Platform.Identity.Interfaces.Mfa;

public interface IBackupCodeStore
{
    Task<bool> TrySaveAsync(
        Guid userId,
        string codeHash,
        DateTimeOffset createdAt,
        CancellationToken cancellationToken = default);

    Task<BackupCodeLookupResult> FindAsync(
        Guid userId,
        string codeHash,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Atomically replaces an account's unused backup codes
    /// with a new collection.
    ///
    /// Previously consumed records remain preserved.
    /// A failed replacement must not invalidate the
    /// existing collection.
    /// </summary>
    Task<bool> TryReplaceUnusedAsync(
    Guid userId,
    IReadOnlyList<BackupCodeRecord> records,
    DateTimeOffset revokedAt,
    CancellationToken cancellationToken = default);
}