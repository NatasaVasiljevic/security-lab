using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Credentials;
using Platform.Identity.Models.Credentials;
using Platform.Identity.Models.PasswordReset;
using Platform.Identity.Options.Sessions;
using Platform.Identity.Services.Credentials;

namespace Platform.Identity.Persistence.Credentials;

/// <summary>
/// Performs an authenticated password change against
/// the account store used by the login system.
///
/// Current password verification, password update,
/// reset token invalidation and session revocation
/// belong to one database transaction.
/// </summary>
public sealed class EfPasswordChangeStore(
    PlatformIdentityDbContext db,
    IPasswordHasher passwordHasher,
    IPasswordPolicy passwordPolicy,
    TimeProvider timeProvider,
    IOptions<SessionOptions> sessionOptions)
    : IPasswordChangeStore
{
    private const int MaxPasswordHashLength = 100;
    private const long TicksPerMicrosecond = 10;

    public Task<PasswordChangeOutcome> TryChangeAsync(
        Guid authenticatedUserId,
        string currentPassword,
        string newPassword,
        CancellationToken cancellationToken = default)
    {
        return TryChangeCoreAsync(
            authenticatedUserId,
            Guid.Empty,
            false,
            currentPassword,
            newPassword,
            cancellationToken);
    }

    public Task<PasswordChangeOutcome> TryChangeForSessionAsync(
        Guid authenticatedUserId,
        Guid sessionHandle,
        string currentPassword,
        string newPassword,
        CancellationToken cancellationToken = default)
    {
        return TryChangeCoreAsync(
            authenticatedUserId,
            sessionHandle,
            true,
            currentPassword,
            newPassword,
            cancellationToken);
    }

    private async Task<PasswordChangeOutcome> TryChangeCoreAsync(
        Guid authenticatedUserId,
        Guid sessionHandle,
        bool requireSession,
        string currentPassword,
        string newPassword,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (authenticatedUserId == Guid.Empty ||
            (requireSession && sessionHandle == Guid.Empty))
        {
            return PasswordChangeOutcome.NotAuthenticated;
        }

        if (string.IsNullOrEmpty(currentPassword) ||
            currentPassword.Length >
                CredentialVerifier.MaxPasswordLength)
        {
            return PasswordChangeOutcome.InvalidCurrentPassword;
        }

        if (passwordPolicy.Check(newPassword).Count > 0)
        {
            return PasswordChangeOutcome.InvalidNewPassword;
        }

        cancellationToken.ThrowIfCancellationRequested();

        if (db.Database.CurrentTransaction is not null ||
            System.Transactions.Transaction.Current is not null)
        {
            return PasswordChangeOutcome.Failed;
        }

        await using IDbContextTransaction transaction =
            await db.Database.BeginTransactionAsync(
                IsolationLevel.ReadCommitted,
                cancellationToken);

        List<UserAccount> matchingAccounts =
            await LockAccountAsync(
                authenticatedUserId,
                cancellationToken);

        if (matchingAccounts.Count != 1)
        {
            return requireSession
                ? PasswordChangeOutcome.NotAuthenticated
                : PasswordChangeOutcome.Failed;
        }

        UserAccount account =
            matchingAccounts[0];

        if (account.Status != AccountStatus.Active)
        {
            return requireSession
                ? PasswordChangeOutcome.NotAuthenticated
                : PasswordChangeOutcome.Failed;
        }

        if (HasConflictingTrackedChanges(authenticatedUserId))
        {
            return PasswordChangeOutcome.Failed;
        }

        List<Session> initiatingSessions = [];

        if (requireSession)
        {
            initiatingSessions =
                await LockSessionAsync(
                    authenticatedUserId,
                    sessionHandle,
                    cancellationToken);

            if (initiatingSessions.Count != 1)
            {
                return PasswordChangeOutcome.NotAuthenticated;
            }
        }

        DateTimeOffset beforeVerification =
            timeProvider.GetUtcNow();

        if (!IsValidTimestamp(beforeVerification))
        {
            return PasswordChangeOutcome.Failed;
        }

        if (requireSession &&
            !IsAuthorizedSession(
                initiatingSessions[0],
                beforeVerification))
        {
            return PasswordChangeOutcome.NotAuthenticated;
        }

        cancellationToken.ThrowIfCancellationRequested();

        bool currentPasswordMatches =
            passwordHasher.Verify(
                currentPassword,
                account.PasswordHash);

        cancellationToken.ThrowIfCancellationRequested();

        if (!currentPasswordMatches ||
            string.IsNullOrWhiteSpace(account.PasswordHash))
        {
            return PasswordChangeOutcome.InvalidCurrentPassword;
        }

        string newPasswordHash =
            passwordHasher.Hash(newPassword);

        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(newPasswordHash) ||
            newPasswordHash.Length > MaxPasswordHashLength)
        {
            return PasswordChangeOutcome.Failed;
        }

        DateTimeOffset afterHashing =
            timeProvider.GetUtcNow();

        if (!IsValidTimestamp(afterHashing) ||
            afterHashing < beforeVerification)
        {
            return PasswordChangeOutcome.Failed;
        }

        DateTimeOffset now =
            NormalizeTimestamp(afterHashing);

        if (!IsValidTimestamp(now))
        {
            return PasswordChangeOutcome.Failed;
        }

        if (requireSession &&
            !IsAuthorizedSession(
                initiatingSessions[0],
                afterHashing))
        {
            return PasswordChangeOutcome.NotAuthenticated;
        }

        bool updated =
            await UpdatePasswordAsync(
                authenticatedUserId,
                account.PasswordHash,
                newPasswordHash,
                cancellationToken);

        if (!updated)
        {
            return PasswordChangeOutcome.Failed;
        }

        await InvalidateResetTokensAsync(
            authenticatedUserId,
            cancellationToken);

        await RevokeSessionsAsync(
            authenticatedUserId,
            now,
            cancellationToken);

        EntityEntry<UserAccount>[] trackedAccounts =
            db.ChangeTracker
                .Entries<UserAccount>()
                .Where(entry =>
                    entry.Entity.Id == authenticatedUserId)
                .ToArray();

        EntityEntry<PasswordResetToken>[] trackedTokens =
            db.ChangeTracker
                .Entries<PasswordResetToken>()
                .Where(entry =>
                    entry.Entity.UserId == authenticatedUserId)
                .ToArray();

        EntityEntry<Session>[] trackedSessions =
            db.ChangeTracker
                .Entries<Session>()
                .Where(entry =>
                    entry.Entity.UserId == authenticatedUserId)
                .ToArray();

        cancellationToken.ThrowIfCancellationRequested();

        await transaction.CommitAsync(
            cancellationToken);

        DetachAffectedEntries(
            trackedAccounts,
            trackedTokens,
            trackedSessions);

        return PasswordChangeOutcome.Success;
    }

    private Task<List<UserAccount>> LockAccountAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        return db.Accounts
            .FromSqlInterpolated(
                $"""
                 SELECT *
                 FROM identity.accounts
                 WHERE id = {userId}
                 FOR UPDATE
                 """)
            .AsNoTracking()
            .ToListAsync(cancellationToken);
    }

    private Task<List<Session>> LockSessionAsync(
        Guid userId,
        Guid sessionHandle,
        CancellationToken cancellationToken)
    {
        return db.Sessions
            .FromSqlInterpolated(
                $"""
                 SELECT *
                 FROM identity.sessions
                 WHERE user_id = {userId}
                   AND session_handle = {sessionHandle}
                 FOR UPDATE
                 """)
            .AsNoTracking()
            .ToListAsync(cancellationToken);
    }

    private bool IsAuthorizedSession(
        Session session,
        DateTimeOffset now)
    {
        SessionOptions options =
            sessionOptions.Value;

        return session.AuthLevel == AuthLevel.Active &&
               session.CreatedAt <= now &&
               session.LastActivityAt <= now &&
               session.IsActiveAt(
                   now,
                   options.ActivityTimeout,
                   options.MfaPendingTimeout);
    }

    private async Task<bool> UpdatePasswordAsync(
        Guid userId,
        string currentPasswordHash,
        string newPasswordHash,
        CancellationToken cancellationToken)
    {
        int updatedRows =
            await db.Accounts
                .Where(account =>
                    account.Id == userId &&
                    account.Status == AccountStatus.Active &&
                    account.PasswordHash == currentPasswordHash)
                .ExecuteUpdateAsync(
                    setters => setters.SetProperty(
                        account => account.PasswordHash,
                        newPasswordHash),
                    cancellationToken);

        return updatedRows == 1;
    }

    private Task<int> InvalidateResetTokensAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        return db.PasswordResetTokens
            .Where(token =>
                token.UserId == userId &&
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
        db.ChangeTracker.DetectChanges();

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