using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Helpers.Mfa;
using Platform.Identity.Interfaces.Mfa;
using Platform.Identity.Models;
using Platform.Identity.Models.Mfa;

namespace Platform.Identity.Persistence.Mfa;

public sealed class EfBackupCodeStore(
    PlatformIdentityDbContext db)
    : IBackupCodeStore, IBackupCodeConsumption
{
    private const int TicksPerMicrosecond = 10;
    private const int MaximumBatchSize = 20;

    public async Task<bool> TrySaveAsync(
        Guid userId,
        string codeHash,
        DateTimeOffset createdAt,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (userId == Guid.Empty ||
            !BackupCodeHashValidator.IsValid(codeHash) ||
            !IsValidTimestamp(createdAt) ||
            HasExistingTransaction())
        {
            return false;
        }

        BackupCodeStorageEntry entry = new(
            Guid.NewGuid(),
            userId,
            codeHash,
            NormalizeTimestamp(createdAt));

        await using IDbContextTransaction transaction =
            await db.Database.BeginTransactionAsync(
                IsolationLevel.ReadCommitted,
                cancellationToken);

        if (!await LockActiveAccountAsync(
                userId,
                cancellationToken))
        {
            return false;
        }

        if (!await InsertAsync(
                entry,
                cancellationToken))
        {
            return false;
        }

        cancellationToken.ThrowIfCancellationRequested();

        await transaction.CommitAsync(cancellationToken);

        return true;
    }

    public async Task<BackupCodeLookupResult> FindAsync(
        Guid userId,
        string codeHash,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (userId == Guid.Empty ||
            !BackupCodeHashValidator.IsValid(codeHash))
        {
            return BackupCodeLookupResult.NotFound();
        }

        List<BackupCodeLookupResult> records =
            await db.Set<BackupCodeStorageEntry>()
                .AsNoTracking()
                .Where(entry =>
                    entry.UserId == userId &&
                    entry.CodeHash == codeHash)
                .Select(entry =>
                    new BackupCodeLookupResult(
                        true,
                        entry.IsUsed,
                        entry.CreatedAt,
                        entry.UsedAt,
                        entry.IsRevoked,
                        entry.RevokedAt))
                .Take(2)
                .ToListAsync(cancellationToken);

        return records.Count == 1
            ? records[0]
            : BackupCodeLookupResult.NotFound();
    }

    public async Task<bool> TryConsumeAsync(
        Guid userId,
        string codeHash,
        DateTimeOffset consumedAt,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (userId == Guid.Empty ||
            !BackupCodeHashValidator.IsValid(codeHash) ||
            !IsValidTimestamp(consumedAt))
        {
            return false;
        }

        DateTimeOffset normalizedTimestamp =
            NormalizeTimestamp(consumedAt);

        int updatedRows =
            await db.Set<BackupCodeStorageEntry>()
                .Where(entry =>
                    entry.UserId == userId &&
                    entry.CodeHash == codeHash &&
                    !entry.IsUsed &&
                    !entry.IsRevoked &&
                    entry.UsedAt == default &&
                    entry.RevokedAt == default &&
                    entry.CreatedAt <= normalizedTimestamp)
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(
                            entry => entry.IsUsed,
                            true)
                        .SetProperty(
                            entry => entry.UsedAt,
                            normalizedTimestamp),
                    cancellationToken);

        return updatedRows == 1;
    }

    public async Task<bool> TryReplaceUnusedAsync(
        Guid userId,
        IReadOnlyList<BackupCodeRecord> records,
        DateTimeOffset revokedAt,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (userId == Guid.Empty ||
            records is not { Count: > 0 } ||
            records.Count > MaximumBatchSize ||
            !IsValidTimestamp(revokedAt) ||
            HasExistingTransaction())
        {
            return false;
        }

        DateTimeOffset normalizedRevokedAt =
            NormalizeTimestamp(revokedAt);

        List<BackupCodeStorageEntry> entries = new();

        HashSet<string> hashes =
            new(StringComparer.Ordinal);

        HashSet<Guid> identifiers = new();

        foreach (BackupCodeRecord record in records)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (record is not { } ||
                !record.IsValid() ||
                record.UserId != userId ||
                record.IsUsed ||
                record.UsedAt != default ||
                !BackupCodeHashValidator.IsValid(
                    record.CodeHash) ||
                !IsValidTimestamp(record.CreatedAt) ||
                record.CreatedAt != revokedAt ||
                !hashes.Add(record.CodeHash) ||
                !identifiers.Add(record.Id))
            {
                return false;
            }

            BackupCodeStorageEntry entry = new(
                record.Id,
                userId,
                record.CodeHash,
                NormalizeTimestamp(record.CreatedAt));

            entries.Add(entry);
        }

        await using IDbContextTransaction transaction =
            await db.Database.BeginTransactionAsync(
                IsolationLevel.ReadCommitted,
                cancellationToken);

        if (!await LockActiveAccountAsync(
                userId,
                cancellationToken))
        {
            return false;
        }

        string[] newHashes = hashes.ToArray();

        bool containsExistingHash =
            await db.Set<BackupCodeStorageEntry>()
                .AsNoTracking()
                .AnyAsync(
                    entry =>
                        entry.UserId == userId &&
                        newHashes.Contains(entry.CodeHash),
                    cancellationToken);

        if (containsExistingHash)
        {
            return false;
        }

        bool containsFutureCode =
            await db.Set<BackupCodeStorageEntry>()
                .AsNoTracking()
                .AnyAsync(
                    entry =>
                        entry.UserId == userId &&
                        !entry.IsUsed &&
                        !entry.IsRevoked &&
                        entry.CreatedAt > normalizedRevokedAt,
                    cancellationToken);

        if (containsFutureCode)
        {
            return false;
        }

        await db.Set<BackupCodeStorageEntry>()
            .Where(entry =>
                entry.UserId == userId &&
                !entry.IsUsed &&
                !entry.IsRevoked)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(
                        entry => entry.IsRevoked,
                        true)
                    .SetProperty(
                        entry => entry.RevokedAt,
                        normalizedRevokedAt),
                cancellationToken);

        foreach (BackupCodeStorageEntry entry in entries)
        {
            if (!await InsertAsync(
                    entry,
                    cancellationToken))
            {
                return false;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();

        await transaction.CommitAsync(cancellationToken);

        return true;
    }

    private async Task<bool> LockActiveAccountAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        List<UserAccount> accounts =
            await db.Accounts
                .FromSqlInterpolated(
                    $"""
                    SELECT *
                    FROM identity.accounts
                    WHERE id = {userId}
                    FOR UPDATE
                    """)
                .AsNoTracking()
                .ToListAsync(cancellationToken);

        return accounts.Count == 1 &&
               accounts[0].Status == AccountStatus.Active;
    }

    private async Task<bool> InsertAsync(
        BackupCodeStorageEntry entry,
        CancellationToken cancellationToken)
    {
        int insertedRows =
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO identity.backup_codes
                (
                    id,
                    user_id,
                    code_hash,
                    created_at,
                    is_used,
                    used_at,
                    is_revoked,
                    revoked_at
                )
                VALUES
                (
                    {entry.Id},
                    {entry.UserId},
                    {entry.CodeHash},
                    {entry.CreatedAt},
                    {false},
                    {entry.UsedAt},
                    {false},
                    {entry.RevokedAt}
                )
                ON CONFLICT DO NOTHING
                """,
                cancellationToken);

        return insertedRows == 1;
    }

    private bool HasExistingTransaction()
    {
        return db.Database.CurrentTransaction is not null ||
               System.Transactions.Transaction.Current
                   is not null;
    }

    private static bool IsValidTimestamp(
        DateTimeOffset timestamp)
    {
        return timestamp != default &&
               timestamp != DateTimeOffset.MaxValue;
    }

    private static DateTimeOffset NormalizeTimestamp(
        DateTimeOffset timestamp)
    {
        DateTimeOffset utcTimestamp =
            timestamp.ToUniversalTime();

        long normalizedTicks =
            utcTimestamp.Ticks -
            utcTimestamp.Ticks % TicksPerMicrosecond;

        return new DateTimeOffset(
            normalizedTicks,
            TimeSpan.Zero);
    }
}