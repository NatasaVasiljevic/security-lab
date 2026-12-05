using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Credentials;
using Platform.Identity.Models.Credentials;
using Platform.Identity.Models.PasswordReset;
using Platform.Identity.Persistence;
using Platform.Identity.Persistence.Credentials;

namespace Platform.Identity.Tests.Integration.Persistence.Credentials;

[TestFixture]
[NonParallelizable]
[Category("IDN-04")]
public sealed class PasswordChangeIsolationTests
    : PasswordChangeIntegrationTestBase
{
    [Test]
    public async Task TryChangeForSessionAsync_StaleTrackedAccount_ShouldRejectPreviousPassword()
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        await using AsyncServiceScope scope =
            Factory.Services.CreateAsyncScope();

        PlatformIdentityDbContext db =
            scope.ServiceProvider
                .GetRequiredService<
                    PlatformIdentityDbContext>();

        IPasswordHasher hasher =
            scope.ServiceProvider
                .GetRequiredService<IPasswordHasher>();

        UserAccount trackedAccount =
            await db.Accounts.SingleAsync(
                value => value.Id == account.Id);

        Assert.That(
            hasher.Verify(
                CurrentPassword,
                trackedAccount.PasswordHash),
            Is.True);

        PasswordChangeOutcome firstOutcome =
            await ChangeAsync(account.Id);

        Assert.That(
            firstOutcome,
            Is.EqualTo(
                PasswordChangeOutcome.Success));

        Guid initiatingSessionId =
            await CreateSessionAsync(account.Id);

        EfPasswordChangeStore store =
            CreateStore(scope.ServiceProvider);

        Guid sessionHandle =
            await GetSessionHandleAsync(initiatingSessionId);

        // Act
        PasswordChangeOutcome secondOutcome =
            await store.TryChangeForSessionAsync(
                account.Id,
                sessionHandle,
                CurrentPassword,
                AnotherPassword);

        // Assert
        Assert.That(
            secondOutcome,
            Is.EqualTo(
                PasswordChangeOutcome.InvalidCurrentPassword));

        await AssertPasswordAsync(
            account.Id,
            NewPassword,
            AnotherPassword);

        await AssertPasswordAsync(
            account.Id,
            NewPassword,
            CurrentPassword);
    }

    [Test]
    public async Task TryChangeForSessionAsync_PendingTargetAccountChanges_ShouldRejectAndPreserveState()
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        Guid tokenId =
            await IssueTokenAsync(account.Id);

        Guid sessionId =
            await CreateSessionAsync(account.Id);

        await using AsyncServiceScope scope =
            Factory.Services.CreateAsyncScope();

        PlatformIdentityDbContext db =
            scope.ServiceProvider
                .GetRequiredService<
                    PlatformIdentityDbContext>();

        IPasswordHasher hasher =
            scope.ServiceProvider
                .GetRequiredService<IPasswordHasher>();

        UserAccount trackedAccount =
            await db.Accounts.SingleAsync(
                value => value.Id == account.Id);

        string pendingHash =
            hasher.Hash(AnotherPassword);

        trackedAccount.SetPasswordHash(
            pendingHash);

        db.ChangeTracker.DetectChanges();

        Assert.That(
            db.Entry(trackedAccount).State,
            Is.EqualTo(EntityState.Modified));

        EfPasswordChangeStore store =
            CreateStore(scope.ServiceProvider);

        Guid sessionHandle =
            await GetSessionHandleAsync(sessionId);

        // Act
        PasswordChangeOutcome outcome =
            await store.TryChangeForSessionAsync(
                account.Id,
                sessionHandle,
                CurrentPassword,
                NewPassword);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(
                outcome,
                Is.EqualTo(
                    PasswordChangeOutcome.Failed));

            Assert.That(
                trackedAccount.PasswordHash,
                Is.EqualTo(pendingHash));

            Assert.That(
                db.Entry(trackedAccount).State,
                Is.EqualTo(EntityState.Modified));
        });

        await AssertPasswordAsync(
            account.Id,
            CurrentPassword,
            NewPassword);

        await AssertUnusedTokenAsync(tokenId);

        await AssertSessionRevocationAsync(
            sessionId,
            false);
    }

    [Test]
    public async Task TryChangeForSessionAsync_PendingTargetSessionChanges_ShouldRejectAndPreserveState()
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        Guid tokenId =
            await IssueTokenAsync(account.Id);

        Guid sessionId =
            await CreateSessionAsync(account.Id);

        await using AsyncServiceScope scope =
            Factory.Services.CreateAsyncScope();

        PlatformIdentityDbContext db =
            scope.ServiceProvider
                .GetRequiredService<
                    PlatformIdentityDbContext>();

        Session trackedSession =
            await db.Sessions.SingleAsync(
                value => value.Id == sessionId);

        DateTimeOffset pendingActivity =
            trackedSession.LastActivityAt.AddSeconds(1);

        trackedSession.Touch(pendingActivity);

        db.ChangeTracker.DetectChanges();

        Assert.That(
            db.Entry(trackedSession).State,
            Is.EqualTo(EntityState.Modified));

        EfPasswordChangeStore store =
            CreateStore(scope.ServiceProvider);

        Guid sessionHandle =
            await GetSessionHandleAsync(sessionId);

        // Act
        PasswordChangeOutcome outcome =
            await store.TryChangeForSessionAsync(
                account.Id,
                sessionHandle,
                CurrentPassword,
                NewPassword);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(
                outcome,
                Is.EqualTo(
                    PasswordChangeOutcome.Failed));

            Assert.That(
                db.Entry(trackedSession).State,
                Is.EqualTo(EntityState.Modified));

            Assert.That(
                trackedSession.LastActivityAt,
                Is.EqualTo(pendingActivity));

            Assert.That(
                trackedSession.RevokedAt.HasValue,
                Is.False);
        });

        await AssertPasswordAsync(
            account.Id,
            CurrentPassword,
            NewPassword);

        await AssertUnusedTokenAsync(tokenId);

        await AssertSessionRevocationAsync(
            sessionId,
            false);

        if (await GetAsync<Session>(sessionId)
            is Session persistedSession)
        {
            Assert.That(
                persistedSession.LastActivityAt,
                Is.Not.EqualTo(pendingActivity));

            return;
        }

        Assert.Fail("Expected session was not found.");
    }

    [Test]
    public async Task TryChangeForSessionAsync_PendingTargetTokenChanges_ShouldRejectAndPreserveState()
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        Guid tokenId =
            await IssueTokenAsync(account.Id);

        Guid sessionId =
            await CreateSessionAsync(account.Id);

        await using AsyncServiceScope scope =
            Factory.Services.CreateAsyncScope();

        PlatformIdentityDbContext db =
            scope.ServiceProvider
                .GetRequiredService<
                    PlatformIdentityDbContext>();

        PasswordResetToken trackedToken =
            await db.PasswordResetTokens.SingleAsync(
                value => value.Id == tokenId);

        DateTimeOffset usedAt =
            trackedToken.CreatedAt.AddSeconds(1);

        bool markedUsed =
            trackedToken.TryMarkAsUsed(usedAt);

        Assert.That(
            markedUsed,
            Is.True);

        db.ChangeTracker.DetectChanges();

        Assert.That(
            db.Entry(trackedToken).State,
            Is.EqualTo(EntityState.Modified));

        EfPasswordChangeStore store =
            CreateStore(scope.ServiceProvider);

        Guid sessionHandle =
            await GetSessionHandleAsync(sessionId);

        // Act
        PasswordChangeOutcome outcome =
            await store.TryChangeForSessionAsync(
                account.Id,
                sessionHandle,
                CurrentPassword,
                NewPassword);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(
                outcome,
                Is.EqualTo(
                    PasswordChangeOutcome.Failed));

            Assert.That(
                trackedToken.IsUsed,
                Is.True);

            Assert.That(
                trackedToken.UsedAt,
                Is.EqualTo(usedAt));

            Assert.That(
                db.Entry(trackedToken).State,
                Is.EqualTo(EntityState.Modified));
        });

        await AssertPasswordAsync(
            account.Id,
            CurrentPassword,
            NewPassword);

        await AssertUnusedTokenAsync(tokenId);

        await AssertSessionRevocationAsync(
            sessionId,
            false);
    }

    [Test]
    public async Task TryChangeForSessionAsync_UnrelatedPendingChanges_ShouldRemainUncommitted()
    {
        // Arrange
        UserAccount owner =
            await CreateAccountAsync();

        UserAccount other =
            await CreateAccountAsync();

        await using AsyncServiceScope scope =
            Factory.Services.CreateAsyncScope();

        PlatformIdentityDbContext db =
            scope.ServiceProvider
                .GetRequiredService<
                    PlatformIdentityDbContext>();

        IPasswordHasher hasher =
            scope.ServiceProvider
                .GetRequiredService<IPasswordHasher>();

        UserAccount unrelatedAccount =
            await db.Accounts.SingleAsync(
                value => value.Id == other.Id);

        string pendingHash =
            hasher.Hash(AnotherPassword);

        unrelatedAccount.SetPasswordHash(
            pendingHash);

        db.ChangeTracker.DetectChanges();

        Assert.That(
            db.Entry(unrelatedAccount).State,
            Is.EqualTo(EntityState.Modified));

        Guid initiatingSessionId =
            await CreateSessionAsync(owner.Id);

        EfPasswordChangeStore store =
            CreateStore(scope.ServiceProvider);

        Guid sessionHandle =
            await GetSessionHandleAsync(initiatingSessionId);

        // Act
        PasswordChangeOutcome outcome =
            await store.TryChangeForSessionAsync(
                owner.Id,
                sessionHandle,
                CurrentPassword,
                NewPassword);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(
                outcome,
                Is.EqualTo(
                    PasswordChangeOutcome.Success));

            Assert.That(
                unrelatedAccount.PasswordHash,
                Is.EqualTo(pendingHash));

            Assert.That(
                db.Entry(unrelatedAccount).State,
                Is.EqualTo(EntityState.Modified));
        });

        await AssertPasswordAsync(
            owner.Id,
            NewPassword,
            CurrentPassword);

        await AssertPasswordAsync(
            other.Id,
            CurrentPassword,
            AnotherPassword);
    }

    [Test]
    public async Task TryChangeForSessionAsync_TrackedTargetEntities_ShouldDetachOnlyAffectedEntriesAfterCommit()
    {
        // Arrange
        UserAccount owner =
            await CreateAccountAsync();

        UserAccount other =
            await CreateAccountAsync();

        Guid tokenId =
            await IssueTokenAsync(owner.Id);

        Guid sessionId =
            await CreateSessionAsync(owner.Id);

        await using AsyncServiceScope scope =
            Factory.Services.CreateAsyncScope();

        PlatformIdentityDbContext db =
            scope.ServiceProvider
                .GetRequiredService<
                    PlatformIdentityDbContext>();

        UserAccount trackedOwner =
            await db.Accounts.SingleAsync(
                value => value.Id == owner.Id);

        UserAccount trackedOther =
            await db.Accounts.SingleAsync(
                value => value.Id == other.Id);

        PasswordResetToken trackedToken =
            await db.PasswordResetTokens.SingleAsync(
                value => value.Id == tokenId);

        Session trackedSession =
            await db.Sessions.SingleAsync(
                value => value.Id == sessionId);

        EfPasswordChangeStore store =
            CreateStore(scope.ServiceProvider);

        Guid sessionHandle =
            await GetSessionHandleAsync(sessionId);

        // Act
        PasswordChangeOutcome outcome =
            await store.TryChangeForSessionAsync(
                owner.Id,
                sessionHandle,
                CurrentPassword,
                NewPassword);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(
                outcome,
                Is.EqualTo(
                    PasswordChangeOutcome.Success));

            Assert.That(
                db.Entry(trackedOwner).State,
                Is.EqualTo(EntityState.Detached));

            Assert.That(
                db.Entry(trackedToken).State,
                Is.EqualTo(EntityState.Detached));

            Assert.That(
                db.Entry(trackedSession).State,
                Is.EqualTo(EntityState.Detached));

            Assert.That(
                db.Entry(trackedOther).State,
                Is.EqualTo(EntityState.Unchanged));

            Assert.That(
                db.ChangeTracker.HasChanges(),
                Is.False);
        });

        await AssertPasswordAsync(
            owner.Id,
            NewPassword,
            CurrentPassword);

        await AssertPasswordAsync(
            other.Id,
            CurrentPassword,
            NewPassword);

        await AssertSessionRevocationAsync(
            sessionId,
            true);

        Assert.That(
            await GetAsync<PasswordResetToken>(
                tokenId),
            Is.Null);
    }
}
