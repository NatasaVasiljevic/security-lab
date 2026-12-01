using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Platform.Identity.Entities;
using Platform.Identity.Interfaces.Accounts;

namespace Platform.Identity.Persistence.Accounts;

/// <summary>
/// IDN-01: <see cref="IAccountRegistrationStore"/> on
/// <see cref="PlatformIdentityDbContext"/> (identity.accounts).
/// </summary>
public sealed class EfAccountRegistrationStore(
    PlatformIdentityDbContext db) : IAccountRegistrationStore
{
    public async Task<IAccountRegistrationUnitOfWork> BeginAsync(
        CancellationToken ct = default) =>
        new UnitOfWork(
            db,
            await db.Database.BeginTransactionAsync(ct));

    private sealed class UnitOfWork(
        PlatformIdentityDbContext db,
        IDbContextTransaction transaction)
        : IAccountRegistrationUnitOfWork
    {
        private bool _committed;

        public DbTransaction Transaction =>
            transaction.GetDbTransaction();

        public Task<bool> EmailExistsAsync(
            string normalizedEmail,
            CancellationToken ct = default) =>
            db.Accounts
                .AsNoTracking()
                .AnyAsync(
                    account => account.Email == normalizedEmail,
                    ct);

        public async Task AddAsync(
            UserAccount account,
            CancellationToken ct = default)
        {
            db.Accounts.Add(account);

            await db.SaveChangesAsync(ct);
        }

        public async Task CommitAsync(
            CancellationToken ct = default)
        {
            await transaction.CommitAsync(ct);

            _committed = true;
        }

        public async ValueTask DisposeAsync()
        {
            // Do not retain tracked entity changes from an
            // uncommitted registration transaction in the
            // scoped Identity DbContext.
            if (!_committed)
                db.ChangeTracker.Clear();

            await transaction.DisposeAsync();
        }
    }
}