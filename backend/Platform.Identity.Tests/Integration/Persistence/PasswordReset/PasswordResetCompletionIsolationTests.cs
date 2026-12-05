using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Credentials;
using Platform.Identity.Interfaces.PasswordReset;
using Platform.Identity.Models.PasswordReset;
using Platform.Identity.Persistence;
using Platform.Identity.Tests.Helpers;

namespace Platform.Identity.Tests.Integration.Persistence.PasswordReset;

[TestFixture]
[NonParallelizable]
[Category("IDN-04")]
public sealed class PasswordResetCompletionIsolationTests
    : PasswordResetCompletionIntegrationTestBase
{
    [Test]
    public async Task TryCompleteAsync_UnrelatedPendingChanges_ShouldPreserveTrackedState()
    {
        // Arrange
        UserAccount owner =
            await CreateAccountAsync();

        UserAccount other =
            await CreateAccountAsync();

        IssuedResetToken issued =
            await IssueTokenAsync(owner.Id);

        await using AsyncServiceScope scope =
            Factory.Services.CreateAsyncScope();

        PlatformIdentityDbContext db =
            scope.ServiceProvider
                .GetRequiredService<PlatformIdentityDbContext>();

        IPasswordResetCompletionStore store =
            scope.ServiceProvider
                .GetRequiredService<IPasswordResetCompletionStore>();

        IPasswordHasher hasher =
            GetService<IPasswordHasher>();

        UserAccount trackedOther =
            await db.Accounts.SingleAsync(
                account => account.Id == other.Id);

        string pendingHash =
            hasher.Hash(AnotherPassword);

        trackedOther.SetPasswordHash(
            pendingHash);

        db.ChangeTracker.DetectChanges();

        Assert.That(
            db.Entry(trackedOther).State,
            Is.EqualTo(EntityState.Modified));

        // Act
        bool completed =
            await store.TryCompleteAsync(
                issued.TokenHash,
                NewPassword);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(completed, Is.True);

            Assert.That(
                db.Entry(trackedOther).State,
                Is.EqualTo(EntityState.Modified));

            Assert.That(
                trackedOther.PasswordHash,
                Is.EqualTo(pendingHash));
        });

        await AssertPasswordAsync(
            owner.Id,
            NewPassword,
            OldPassword);

        await AssertPasswordAsync(
            other.Id,
            OldPassword,
            AnotherPassword);

        await AssertTokenStateAsync(
            issued.Id,
            true);
    }

    [Test]
    public async Task TryCompleteAsync_TargetAccountHasPendingChanges_ShouldRejectReset()
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        IssuedResetToken issued =
            await IssueTokenAsync(account.Id);

        await using AsyncServiceScope scope =
            Factory.Services.CreateAsyncScope();

        PlatformIdentityDbContext db =
            scope.ServiceProvider
                .GetRequiredService<PlatformIdentityDbContext>();

        IPasswordResetCompletionStore store =
            scope.ServiceProvider
                .GetRequiredService<IPasswordResetCompletionStore>();

        UserAccount trackedAccount =
            await db.Accounts.SingleAsync(
                value => value.Id == account.Id);

        trackedAccount.Status =
            AccountStatus.Blocked;

        db.ChangeTracker.DetectChanges();

        // Act
        bool completed =
            await store.TryCompleteAsync(
                issued.TokenHash,
                NewPassword);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(completed, Is.False);

            Assert.That(
                db.Entry(trackedAccount).State,
                Is.EqualTo(EntityState.Modified));

            Assert.That(
                trackedAccount.Status,
                Is.EqualTo(AccountStatus.Blocked));
        });

        Assert.That(
            await GetAsync<UserAccount>(account.Id),
            Has.Property(nameof(UserAccount.Status))
                .EqualTo(AccountStatus.Active));

        await AssertPasswordAsync(
            account.Id,
            OldPassword,
            NewPassword);

        await AssertTokenStateAsync(
            issued.Id,
            false);
    }

    [Test]
    public async Task TryCompleteAsync_TargetSessionHasPendingChanges_ShouldRejectReset()
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        IssuedResetToken issued =
            await IssueTokenAsync(account.Id);

        (string RawToken, Session Session) session =
            await SessionTestData.CreateAsync(
                Factory,
                account.Id);

        await using AsyncServiceScope scope =
            Factory.Services.CreateAsyncScope();

        PlatformIdentityDbContext db =
            scope.ServiceProvider
                .GetRequiredService<PlatformIdentityDbContext>();

        IPasswordResetCompletionStore store =
            scope.ServiceProvider
                .GetRequiredService<IPasswordResetCompletionStore>();

        Session trackedSession =
            await db.Sessions.SingleAsync(
                value => value.Id == session.Session.Id);

        trackedSession.Touch(
            trackedSession.LastActivityAt.AddMinutes(1));

        db.ChangeTracker.DetectChanges();

        // Act
        bool completed =
            await store.TryCompleteAsync(
                issued.TokenHash,
                NewPassword);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(completed, Is.False);

            Assert.That(
                db.Entry(trackedSession).State,
                Is.EqualTo(EntityState.Modified));
        });

        Assert.That(
            await GetAsync<Session>(session.Session.Id),
            Has.Property(nameof(Session.RevokedAt))
                .Null);

        await AssertPasswordAsync(
            account.Id,
            OldPassword,
            NewPassword);

        await AssertTokenStateAsync(
            issued.Id,
            false);
    }

    [Test]
    public async Task TryCompleteAsync_TargetTokenHasPendingChanges_ShouldRejectReset()
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        IssuedResetToken issued =
            await IssueTokenAsync(account.Id);

        await using AsyncServiceScope scope =
            Factory.Services.CreateAsyncScope();

        PlatformIdentityDbContext db =
            scope.ServiceProvider
                .GetRequiredService<PlatformIdentityDbContext>();

        IPasswordResetCompletionStore store =
            scope.ServiceProvider
                .GetRequiredService<IPasswordResetCompletionStore>();

        PasswordResetToken trackedToken =
            await db.PasswordResetTokens.SingleAsync(
                value => value.Id == issued.Id);

        TimeProvider clock =
            GetService<TimeProvider>();

        bool marked =
            trackedToken.TryMarkAsUsed(
                clock.GetUtcNow());

        Assert.That(marked, Is.True);

        db.ChangeTracker.DetectChanges();

        // Act
        bool completed =
            await store.TryCompleteAsync(
                issued.TokenHash,
                NewPassword);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(completed, Is.False);

            Assert.That(
                db.Entry(trackedToken).State,
                Is.EqualTo(EntityState.Modified));

            Assert.That(
                trackedToken.IsUsed,
                Is.True);
        });

        await AssertPasswordAsync(
            account.Id,
            OldPassword,
            NewPassword);

        await AssertTokenStateAsync(
            issued.Id,
            false);
    }

    [Test]
    public async Task TryCompleteAsync_TrackedTargetEntities_ShouldDetachAfterCommit()
    {
        // Arrange
        UserAccount owner =
            await CreateAccountAsync();

        UserAccount other =
            await CreateAccountAsync();

        IssuedResetToken first =
            await IssueTokenAsync(owner.Id);

        IssuedResetToken second =
            await IssueTokenAsync(owner.Id);

        (string RawToken, Session Session) session =
            await SessionTestData.CreateAsync(
                Factory,
                owner.Id);

        await using AsyncServiceScope scope =
            Factory.Services.CreateAsyncScope();

        PlatformIdentityDbContext db =
            scope.ServiceProvider
                .GetRequiredService<PlatformIdentityDbContext>();

        IPasswordResetCompletionStore store =
            scope.ServiceProvider
                .GetRequiredService<IPasswordResetCompletionStore>();

        UserAccount trackedOwner =
            await db.Accounts.SingleAsync(
                value => value.Id == owner.Id);

        UserAccount trackedOther =
            await db.Accounts.SingleAsync(
                value => value.Id == other.Id);

        PasswordResetToken trackedFirst =
            await db.PasswordResetTokens.SingleAsync(
                value => value.Id == first.Id);

        PasswordResetToken trackedSecond =
            await db.PasswordResetTokens.SingleAsync(
                value => value.Id == second.Id);

        Session trackedSession =
            await db.Sessions.SingleAsync(
                value => value.Id == session.Session.Id);

        // Act
        bool completed =
            await store.TryCompleteAsync(
                first.TokenHash,
                NewPassword);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(completed, Is.True);

            Assert.That(
                db.Entry(trackedOwner).State,
                Is.EqualTo(EntityState.Detached));

            Assert.That(
                db.Entry(trackedFirst).State,
                Is.EqualTo(EntityState.Detached));

            Assert.That(
                db.Entry(trackedSecond).State,
                Is.EqualTo(EntityState.Detached));

            Assert.That(
                db.Entry(trackedSession).State,
                Is.EqualTo(EntityState.Detached));

            Assert.That(
                db.Entry(trackedOther).State,
                Is.EqualTo(EntityState.Unchanged));
        });

        UserAccount reloadedOwner =
            await db.Accounts.SingleAsync(
                value => value.Id == owner.Id);

        PasswordResetToken reloadedToken =
            await db.PasswordResetTokens.SingleAsync(
                value => value.Id == first.Id);

        Session reloadedSession =
            await db.Sessions.SingleAsync(
                value => value.Id == session.Session.Id);

        IPasswordHasher hasher =
            GetService<IPasswordHasher>();

        Assert.Multiple(() =>
        {
            Assert.That(
                hasher.Verify(
                    NewPassword,
                    reloadedOwner.PasswordHash),
                Is.True);

            Assert.That(
                reloadedToken.IsUsed,
                Is.True);

            Assert.That(
                reloadedSession.RevokedAt.HasValue,
                Is.True);

            Assert.That(
                db.ChangeTracker.HasChanges(),
                Is.False);
        });

        Assert.That(
            await db.PasswordResetTokens.AnyAsync(
                value => value.Id == second.Id),
            Is.False);
    }
}
