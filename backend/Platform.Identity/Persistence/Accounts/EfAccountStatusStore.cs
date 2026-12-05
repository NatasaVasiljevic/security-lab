using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Persistence;
using Platform.Identity.Interfaces.Accounts;
using Platform.Identity.Interfaces.Sessions;

namespace Platform.Identity.Persistence.Accounts;

/// <summary>
/// IDN-03: writes the status to <c>identity.accounts</c>, the table login reads. The status change and the
/// session revocation use one <see cref="PlatformIdentityDbContext"/>, so they share one transaction. This
/// depends on the scoped store and <see cref="ISessionManager"/> being resolved in the same DI scope so both
/// receive the same context instance.
/// </summary>
public sealed class EfAccountStatusStore(PlatformIdentityDbContext db, ISessionManager sessionManager) : IAccountStatusStore
{
    public async Task<IAccountStatusUnitOfWork> BeginAsync(CancellationToken ct = default) =>
        new UnitOfWork(db, await db.Database.BeginTransactionAsync(ct), sessionManager);

    private sealed class UnitOfWork(PlatformIdentityDbContext db, IDbContextTransaction transaction, ISessionManager sessionManager)
        : IAccountStatusUnitOfWork
    {
        public DbTransaction Transaction => transaction.GetDbTransaction();

        // FOR UPDATE serializes concurrent changes of the same account (same pattern as REV-05).
        public Task<UserAccount?> FindForUpdateAsync(Guid accountId, CancellationToken ct = default) =>
            db.Accounts.FromSqlInterpolated($"""
                SELECT * FROM identity.accounts WHERE id = {accountId} FOR UPDATE
                """).SingleOrDefaultAsync(ct);

        public async Task<int> ApplyAsync(UserAccount account, AccountStatus newStatus, CancellationToken ct = default)
        {
            account.Status = newStatus;
            await db.SaveChangesAsync(ct);

            // Blocked and archived accounts lose all sessions at once (IDN-03, UC-05).
            return newStatus is AccountStatus.Blocked or AccountStatus.Archived
                ? await sessionManager.RevokeAllForUser(account.Id, "account status change", ct)
                : 0;
        }

        // IDN-05: the row lock from FindForUpdateAsync serializes administrator writes to the account (unlock,
        // status change). It does not hold back logins during an unlock: the account is still locked in the
        // committed row, and the login UPDATEs match only unlocked rows, so they skip it without waiting and
        // charge nothing. CredentialVerifier refuses an attempt that was not charged (also one that only set the
        // lockout cleared here), even when its later read already shows the account unlocked
        // (AccountLockoutTests.Login_in_flight_during_an_admin_unlock_..., Login_that_sets_the_lockout_itself_...).
        public async Task<DateTimeOffset?> ClearLockoutAsync(UserAccount account, DateTimeOffset now, CancellationToken ct = default)
        {
            if (account.LockoutEnd is not { } end || end <= now)
                return null;

            account.ClearLockout();
            await db.SaveChangesAsync(ct);
            return end;
        }

        // IDN-05 (#270): the account row is locked first (FindForUpdateAsync, FOR UPDATE), then the MFA row. MFA
        // operations in a unit of work also take the account row first (FOR SHARE in
        // EfMfaCredentialsStore.TryLockActiveSessionAsync), so they queue behind this unlock.
        // RecordFailedAttemptAsync runs as one statement outside a transaction: it locks only the MFA row and never
        // waits on the account row, so there is no lock cycle either. A wrong code in flight during the unlock is
        // that UPDATE, whose WHERE matches only unlocked rows: it skips the still-locked committed row, counts
        // nothing and is refused as locked, so it is not a free guess. After the commit the next code is checked
        // against the cleared row. NO KEY UPDATE and not UPDATE, because the key is not changed.
        public async Task<DateTimeOffset?> ClearMfaLockoutAsync(Guid accountId, DateTimeOffset now, CancellationToken ct = default)
        {
            var credentials = await db.MfaCredentials.FromSqlInterpolated($"""
                SELECT * FROM identity.mfa_credentials WHERE user_id = {accountId} FOR NO KEY UPDATE
                """).SingleOrDefaultAsync(ct);

            if (credentials?.MfaLockedUntil is not { } end || end <= now)
                return null;

            credentials.MfaFailedAttempts = 0;
            credentials.MfaLockedUntil = null;
            await db.SaveChangesAsync(ct);
            return end;
        }

        public Task CommitAsync(CancellationToken ct = default) => transaction.CommitAsync(ct);

        public ValueTask DisposeAsync() => transaction.DisposeAsync();
    }
}
