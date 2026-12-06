using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Helpers.Mfa;
using Platform.Identity.Interfaces.Mfa;
using Platform.Identity.Models;
using Platform.Identity.Models.Mfa;
using System.Data.Common;
using System.Security.Cryptography;
using Microsoft.Extensions.Options;
using Platform.Audit.Contracts;
using Platform.Identity.Models.Credentials;
using Platform.Identity.Options.Sessions;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Models.Sessions;
using Platform.Identity.Services.Sessions;

namespace Platform.Identity.Persistence.Mfa;

public sealed class EfBackupCodeStore(
    PlatformIdentityDbContext db,
    TimeProvider clock,
    IOptions<SessionOptions> sessionOptions,
    ITransactionalAuditWriter auditWriter,
    ISensitiveChangeSessionRotation sessionRotation)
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

    public Task<bool> TryReplaceUnusedAsync(
    Guid userId,
    IReadOnlyList<BackupCodeRecord> records,
    DateTimeOffset revokedAt,
    CancellationToken cancellationToken = default)
    {
        return ReplaceUnusedCoreAsync(
            userId,
            records,
            revokedAt,
            token => LockActiveAccountAsync(userId, token),
            (_, _, _) => Task.FromResult(true),
            cancellationToken);
    }

    private async Task<bool> ReplaceUnusedCoreAsync(
    Guid userId,
    IReadOnlyList<BackupCodeRecord> records,
    DateTimeOffset revokedAt,
    Func<CancellationToken, Task<bool>> lockAndAuthorizeAsync,
    Func<int, DbTransaction, CancellationToken, Task<bool>>
        finalizeAsync,
    CancellationToken cancellationToken)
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

        if (!await lockAndAuthorizeAsync(cancellationToken))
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

        int revokedRows =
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
                if (!await finalizeAsync(
                revokedRows,
                transaction.GetDbTransaction(),
                cancellationToken))
                {
                    return false;
                }

        cancellationToken.ThrowIfCancellationRequested();

        await transaction.CommitAsync(cancellationToken);

        return true;
    }
            public async Task<(bool Stored, RotatedSession? Session)>
        TryReplaceForVerifiedSessionAsync(
            string rawToken,
            Session session,
            VerifiedCredentialStamp stamp,
            IReadOnlyList<BackupCodeRecord> records,
            DateTimeOffset revokedAt,
            string correlationId,
            CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(rawToken) ||
            session.UserId == Guid.Empty ||
            session.Id == Guid.Empty ||
            session.AuthLevel != AuthLevel.Active ||
            stamp.AccountId != session.UserId ||
            string.IsNullOrWhiteSpace(correlationId))
        {
            return (false, default);
        }

        byte[] tokenHash =
            SessionTokenGenerator.Hash(rawToken);

        if (!CryptographicOperations.FixedTimeEquals(
                tokenHash,
                session.TokenHash))
        {
            return (false, default);
        }

        RotatedSession? rotatedSession = default;

        bool stored = await ReplaceUnusedCoreAsync(
            session.UserId,
            records,
            revokedAt,
            token => LockAndAuthorizeGenerationAsync(
                session,
                stamp,
                token),
            async (revokedRows, transaction, token) =>
            {
                bool auditRecorded =
                    await WriteGenerationAuditAsync(
                        session.UserId,
                        revokedRows,
                        correlationId,
                        transaction,
                        token);

                if (!auditRecorded)
                {
                    return false;
                }

                token.ThrowIfCancellationRequested();

                rotatedSession =
                    await sessionRotation.RotateInTransactionAsync(
                        rawToken,
                        session.UserId,
                        correlationId,
                        transaction,
                        token);

                return rotatedSession is not null;
            },
            cancellationToken);

        return stored && rotatedSession is { } rotated
            ? (true, rotated)
            : (false, default);
    }

    private async Task<bool> LockAndAuthorizeGenerationAsync(
        Session session,
        VerifiedCredentialStamp stamp,
        CancellationToken cancellationToken)
    {
        List<UserAccount> accounts =
            await db.Accounts
                .FromSqlInterpolated(
                    $"""
                    SELECT *
                    FROM identity.accounts
                    WHERE id = {session.UserId}
                    FOR UPDATE
                    """)
                .AsNoTracking()
                .ToListAsync(cancellationToken);

        if (accounts.Count != 1)
        {
            return false;
        }

        UserAccount account = accounts[0];

        if (account.Status != AccountStatus.Active ||
            !stamp.Matches(account.Id, account.PasswordHash))
        {
            return false;
        }

        List<Session> sessions =
            await db.Sessions
                .FromSqlInterpolated(
                    $"""
                    SELECT *
                    FROM identity.sessions
                    WHERE id = {session.Id}
                    FOR NO KEY UPDATE
                    """)
                .AsNoTracking()
                .ToListAsync(cancellationToken);

        if (sessions.Count != 1)
        {
            return false;
        }

        Session current = sessions[0];

        if (current.UserId != account.Id ||
            current.AuthLevel != AuthLevel.Active ||
            !CryptographicOperations.FixedTimeEquals(
                current.TokenHash,
                session.TokenHash))
        {
            return false;
        }

        List<MfaCredentials> credentials =
            await db.MfaCredentials
                .FromSqlInterpolated(
                    $"""
                    SELECT *
                    FROM identity.mfa_credentials
                    WHERE user_id = {account.Id}
                    FOR NO KEY UPDATE
                    """)
                .AsNoTracking()
                .ToListAsync(cancellationToken);

        if (credentials.Count != 1 ||
            !credentials[0].MfaEnabled)
        {
            return false;
        }

        DateTimeOffset now = clock.GetUtcNow();

        if (account.LockoutEnd is { } accountLockedUntil &&
            accountLockedUntil > now)
        {
            return false;
        }

        if (credentials[0].MfaLockedUntil is { } mfaLockedUntil &&
            mfaLockedUntil > now)
        {
            return false;
        }

        return current.CreatedAt <= now &&
               current.LastActivityAt <= now &&
               current.IsActiveAt(
                   now,
                   sessionOptions.Value.ActivityTimeout,
                   sessionOptions.Value.MfaPendingTimeout);
    }

    private async Task<bool> WriteGenerationAuditAsync(
        Guid userId,
        int revokedRows,
        string correlationId,
        DbTransaction transaction,
        CancellationToken cancellationToken)
    {
        AuditContext context = new(
            AuditActor.ForUser(userId),
            correlationId);

        AuditResourceRef resource = new(
            AuditResourceTypes.Account,
            userId.ToString("D"));

        if (revokedRows > 0)
        {
            AuditWriteResult revoked =
                await WriteBackupCodeAuditAsync(
                    AuditEventTypes.AuthMfaBackupCodesRevoked,
                    resource,
                    context,
                    transaction,
                    cancellationToken);

            if (!revoked.IsRecorded)
            {
                return false;
            }
        }

        AuditWriteResult generated =
            await WriteBackupCodeAuditAsync(
                AuditEventTypes.AuthMfaBackupCodesGenerated,
                resource,
                context,
                transaction,
                cancellationToken);

        return generated.IsRecorded;
    }

    private ValueTask<AuditWriteResult> WriteBackupCodeAuditAsync(
        string eventType,
        AuditResourceRef resource,
        AuditContext context,
        DbTransaction transaction,
        CancellationToken cancellationToken)
    {
        AuditEventDraft draft = new(
            eventType,
            AuditOutcome.Success,
            Resource: resource);

        return auditWriter.WriteAsync(
            draft,
            context,
            transaction,
            cancellationToken);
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
        return timestamp.UtcTicks >= TicksPerMicrosecond &&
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
