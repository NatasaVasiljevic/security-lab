using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Helpers.PasswordReset;
using Platform.Identity.Interfaces.Credentials;
using Platform.Identity.Interfaces.PasswordReset;
using Platform.Identity.Models.PasswordReset;

namespace Platform.Identity.Persistence.PasswordReset;

public sealed class EfPasswordResetCompletionStore(
    PlatformIdentityDbContext db,
    IPasswordHasher passwordHasher,
    IPasswordPolicy passwordPolicy,
    TimeProvider timeProvider)
    : IPasswordResetCompletionStore
{
    private const int MaxPasswordHashLength = 100;
    private const long TicksPerMicrosecond = 10;

    public async Task<bool> TryCompleteAsync(
        string tokenHash,
        string newPassword,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!PasswordResetCompletionHashValidator.IsValid(
                tokenHash) ||
            passwordPolicy.Check(newPassword).Count > 0)
        {
            return false;
        }

        if (db.Database.CurrentTransaction is not null ||
            System.Transactions.Transaction.Current is not null)
        {
            return false;
        }

        await using IDbContextTransaction transaction =
            await db.Database.BeginTransactionAsync(
                IsolationLevel.ReadCommitted,
                cancellationToken);

        Guid userId = await FindTokenOwnerAsync(
            tokenHash,
            cancellationToken);

        if (userId == Guid.Empty)
        {
            return false;
        }

        if (!await LockActiveAccountAsync(
                userId,
                cancellationToken))
        {
            return false;
        }

        if (HasConflictingTrackedChanges(userId))
        {
            return false;
        }

        List<PasswordResetToken> matchingTokens =
            await LockTokenAsync(
                tokenHash,
                cancellationToken);

        if (matchingTokens.Count != 1)
        {
            return false;
        }

        PasswordResetToken resetToken =
            matchingTokens[0];

        DateTimeOffset beforeHashing =
            timeProvider.GetUtcNow();

        if (resetToken.UserId != userId ||
            !IsValidTimestamp(beforeHashing) ||
            !resetToken.CanBeUsed(beforeHashing))
        {
            return false;
        }

        cancellationToken.ThrowIfCancellationRequested();

        string newPasswordHash =
            passwordHasher.Hash(newPassword);

        if (string.IsNullOrWhiteSpace(newPasswordHash) ||
            newPasswordHash.Length > MaxPasswordHashLength)
        {
            return false;
        }

        cancellationToken.ThrowIfCancellationRequested();

        DateTimeOffset afterHashing =
            timeProvider.GetUtcNow();

        if (!IsValidTimestamp(afterHashing) ||
            afterHashing < beforeHashing)
        {
            return false;
        }

        DateTimeOffset now =
            NormalizeTimestamp(afterHashing);

        if (!resetToken.TryMarkAsUsed(now))
        {
            return false;
        }

        bool consumed = await ConsumeTokenAsync(
            resetToken,
            tokenHash,
            now,
            cancellationToken);

        if (!consumed)
        {
            return false;
        }

        bool updated = await UpdatePasswordAsync(
            userId,
            newPasswordHash,
            cancellationToken);

        if (!updated)
        {
            return false;
        }

        await InvalidateOtherTokensAsync(
            userId,
            resetToken.Id,
            cancellationToken);

        await RevokeSessionsAsync(
            userId,
            now,
            cancellationToken);

        EntityEntry<UserAccount>[] trackedAccounts =
            db.ChangeTracker
                .Entries<UserAccount>()
                .Where(entry =>
                    entry.Entity.Id == userId)
                .ToArray();

        EntityEntry<PasswordResetToken>[] trackedTokens =
            db.ChangeTracker
                .Entries<PasswordResetToken>()
                .Where(entry =>
                    entry.Entity.UserId == userId)
                .ToArray();

        EntityEntry<Session>[] trackedSessions =
            db.ChangeTracker
                .Entries<Session>()
                .Where(entry =>
                    entry.Entity.UserId == userId)
                .ToArray();

        cancellationToken.ThrowIfCancellationRequested();

        await transaction.CommitAsync(
            cancellationToken);

        DetachAffectedEntries(
            trackedAccounts,
            trackedTokens,
            trackedSessions);

        return true;
    }

    private async Task<Guid> FindTokenOwnerAsync(
        string tokenHash,
        CancellationToken cancellationToken)
    {
        List<Guid> matchingOwners =
            await db.PasswordResetTokens
                .AsNoTracking()
                .Where(token =>
                    token.TokenHash == tokenHash &&
                    !token.IsUsed)
                .OrderBy(token => token.Id)
                .Select(token => token.UserId)
                .Take(2)
                .ToListAsync(cancellationToken);

        return matchingOwners.Count == 1
            ? matchingOwners[0]
            : Guid.Empty;
    }

    private async Task<bool> LockActiveAccountAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        List<UserAccount> matchingAccounts =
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

        return matchingAccounts.Count == 1 &&
               matchingAccounts[0].Status ==
                   AccountStatus.Active;
    }

    private Task<List<PasswordResetToken>> LockTokenAsync(
        string tokenHash,
        CancellationToken cancellationToken)
    {
        return db.PasswordResetTokens
            .FromSqlInterpolated(
                $"""
                SELECT *
                FROM identity.password_reset_tokens
                WHERE token_hash = {tokenHash}
                FOR UPDATE
                """)
            .AsNoTracking()
            .ToListAsync(cancellationToken);
    }

    private async Task<bool> ConsumeTokenAsync(
        PasswordResetToken resetToken,
        string tokenHash,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        DateTimeOffset unusedAt = default;

        int updatedRows =
            await db.PasswordResetTokens
                .Where(token =>
                    token.Id == resetToken.Id &&
                    token.UserId == resetToken.UserId &&
                    token.TokenHash == tokenHash &&
                    token.CreatedAt <= now &&
                    token.ExpiresAt > now &&
                    !token.IsUsed &&
                    token.UsedAt == unusedAt)
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(
                            token => token.IsUsed,
                            true)
                        .SetProperty(
                            token => token.UsedAt,
                            now),
                    cancellationToken);

        return updatedRows == 1;
    }

    private async Task<bool> UpdatePasswordAsync(
        Guid userId,
        string newPasswordHash,
        CancellationToken cancellationToken)
    {
        int updatedRows =
            await db.Accounts
                .Where(account =>
                    account.Id == userId &&
                    account.Status == AccountStatus.Active)
                .ExecuteUpdateAsync(
                    setters => setters.SetProperty(
                        account => account.PasswordHash,
                        newPasswordHash),
                    cancellationToken);

        return updatedRows == 1;
    }

    private Task<int> InvalidateOtherTokensAsync(
        Guid userId,
        Guid consumedTokenId,
        CancellationToken cancellationToken)
    {
        return db.PasswordResetTokens
            .Where(token =>
                token.UserId == userId &&
                token.Id != consumedTokenId &&
                !token.IsUsed)
            .ExecuteDeleteAsync(cancellationToken);
    }

    private Task<int> RevokeSessionsAsync(
        Guid userId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        return db.Sessions
            .Where(session =>
                session.UserId == userId &&
                !session.RevokedAt.HasValue)
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(
                    session => session.RevokedAt,
                    (DateTimeOffset?)now),
                cancellationToken);
    }

    private bool HasConflictingTrackedChanges(
        Guid userId)
    {
        bool accountConflict =
            db.ChangeTracker
                .Entries<UserAccount>()
                .Any(entry =>
                    entry.Entity.Id == userId &&
                    entry.State != EntityState.Unchanged);

        bool tokenConflict =
            db.ChangeTracker
                .Entries<PasswordResetToken>()
                .Any(entry =>
                    (entry.Entity.UserId == userId ||
                     entry.Property(token => token.UserId)
                         .OriginalValue == userId) &&
                    entry.State != EntityState.Unchanged);

        bool sessionConflict =
            db.ChangeTracker
                .Entries<Session>()
                .Any(entry =>
                    (entry.Entity.UserId == userId ||
                     entry.Property(session => session.UserId)
                         .OriginalValue == userId) &&
                    entry.State != EntityState.Unchanged);

        return accountConflict ||
               tokenConflict ||
               sessionConflict;
    }

    private static void DetachAffectedEntries(
        IEnumerable<EntityEntry<UserAccount>> accounts,
        IEnumerable<EntityEntry<PasswordResetToken>> tokens,
        IEnumerable<EntityEntry<Session>> sessions)
    {
        foreach (EntityEntry<PasswordResetToken> entry in tokens)
        {
            entry.State = EntityState.Detached;
        }

        foreach (EntityEntry<Session> entry in sessions)
        {
            entry.State = EntityState.Detached;
        }

        foreach (EntityEntry<UserAccount> entry in accounts)
        {
            entry.State = EntityState.Detached;
        }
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
        long utcTicks =
            timestamp.UtcDateTime.Ticks;

        long normalizedTicks =
            utcTicks -
            utcTicks % TicksPerMicrosecond;

        return new DateTimeOffset(
            normalizedTicks,
            TimeSpan.Zero);
    }
}
