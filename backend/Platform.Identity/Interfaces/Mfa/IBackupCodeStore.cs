using Platform.Identity.Models;
using Platform.Identity.Models.Mfa;
using Platform.Identity.Entities;
using Platform.Identity.Models.Credentials;
using Platform.Identity.Models.Sessions;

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

    Task<(bool Stored, RotatedSession? Session)>
    TryReplaceForVerifiedSessionAsync(
        string rawToken,
        Session session,
        VerifiedCredentialStamp stamp,
        IReadOnlyList<BackupCodeRecord> records,
        DateTimeOffset revokedAt,
        string correlationId,
        CancellationToken cancellationToken = default);
}