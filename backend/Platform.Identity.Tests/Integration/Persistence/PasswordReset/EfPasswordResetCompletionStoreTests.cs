using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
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
public sealed class EfPasswordResetCompletionStoreTests
    : PasswordResetCompletionIntegrationTestBase
{
    [Test]
    public async Task TryCompleteAsync_ValidToken_ShouldChangePasswordAndConsumeToken()
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        IssuedResetToken issued =
            await IssueTokenAsync(account.Id);

        IPasswordResetCompletionStore store =
            GetService<IPasswordResetCompletionStore>();

        // Act
        bool completed =
            await store.TryCompleteAsync(
                issued.TokenHash,
                NewPassword);

        // Assert
        Assert.That(completed, Is.True);

        await AssertPasswordAsync(
            account.Id,
            NewPassword,
            OldPassword);

        await AssertTokenStateAsync(
            issued.Id,
            true);
    }

    [Test]
    public async Task TryCompleteAsync_ReusedToken_ShouldRejectSecondReset()
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        IssuedResetToken issued =
            await IssueTokenAsync(account.Id);

        IPasswordResetCompletionStore store =
            GetService<IPasswordResetCompletionStore>();

        bool firstCompleted =
            await store.TryCompleteAsync(
                issued.TokenHash,
                NewPassword);

        Assert.That(firstCompleted, Is.True);

        // Act
        bool secondCompleted =
            await store.TryCompleteAsync(
                issued.TokenHash,
                AnotherPassword);

        // Assert
        Assert.That(secondCompleted, Is.False);

        await AssertPasswordAsync(
            account.Id,
            NewPassword,
            AnotherPassword);

        await AssertTokenStateAsync(
            issued.Id,
            true);
    }

    [Test]
    public async Task TryCompleteAsync_UnknownToken_ShouldPreserveAccount()
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        IssuedResetToken issued =
            await IssueTokenAsync(account.Id);

        IResetTokenGenerator generator =
            GetService<IResetTokenGenerator>();

        string unknownToken =
            generator.GenerateToken();

        bool hashed =
            generator.TryComputeHash(
                unknownToken,
                out string unknownHash);

        Assert.That(hashed, Is.True);

        IPasswordResetCompletionStore store =
            GetService<IPasswordResetCompletionStore>();

        // Act
        bool completed =
            await store.TryCompleteAsync(
                unknownHash,
                NewPassword);

        // Assert
        Assert.That(completed, Is.False);

        await AssertPasswordAsync(
            account.Id,
            OldPassword,
            NewPassword);

        await AssertTokenStateAsync(
            issued.Id,
            false);
    }

    [Test]
    public async Task TryCompleteAsync_ExpiredToken_ShouldPreservePasswordAndToken()
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        IssuedResetToken issued =
            await IssueTokenAsync(
                account.Id,
                createdMinutesAgo: 31);

        IPasswordResetCompletionStore store =
            GetService<IPasswordResetCompletionStore>();

        // Act
        bool completed =
            await store.TryCompleteAsync(
                issued.TokenHash,
                NewPassword);

        // Assert
        Assert.That(completed, Is.False);

        await AssertPasswordAsync(
            account.Id,
            OldPassword,
            NewPassword);

        await AssertTokenStateAsync(
            issued.Id,
            false);
    }

    [Test]
    public async Task TryCompleteAsync_FutureToken_ShouldPreservePasswordAndToken()
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        IssuedResetToken issued =
            await IssueTokenAsync(
                account.Id,
                createdMinutesAgo: -5);

        IPasswordResetCompletionStore store =
            GetService<IPasswordResetCompletionStore>();

        // Act
        bool completed =
            await store.TryCompleteAsync(
                issued.TokenHash,
                NewPassword);

        // Assert
        Assert.That(completed, Is.False);

        await AssertPasswordAsync(
            account.Id,
            OldPassword,
            NewPassword);

        await AssertTokenStateAsync(
            issued.Id,
            false);
    }

    [TestCase(AccountStatus.Blocked)]
    [TestCase(AccountStatus.Archived)]
    public async Task TryCompleteAsync_InactiveAccount_ShouldPreservePasswordAndToken(
        AccountStatus status)
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        IssuedResetToken issued =
            await IssueTokenAsync(account.Id);

        await UserTestData.SetStatusAsync(
            Factory,
            account.Id,
            status);

        IPasswordResetCompletionStore store =
            GetService<IPasswordResetCompletionStore>();

        // Act
        bool completed =
            await store.TryCompleteAsync(
                issued.TokenHash,
                NewPassword);

        // Assert
        Assert.That(completed, Is.False);

        await AssertPasswordAsync(
            account.Id,
            OldPassword,
            NewPassword);

        await AssertTokenStateAsync(
            issued.Id,
            false);

        Assert.That(
            await GetAsync<UserAccount>(account.Id),
            Has.Property(nameof(UserAccount.Status))
                .EqualTo(status));
    }

    [TestCase("")]
    [TestCase("weak")]
    [TestCase("123456789012")]
    [TestCase("passwordpassword")]
    public async Task TryCompleteAsync_InvalidPassword_ShouldPreservePasswordAndToken(
        string password)
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        IssuedResetToken issued =
            await IssueTokenAsync(account.Id);

        IPasswordResetCompletionStore store =
            GetService<IPasswordResetCompletionStore>();

        // Act
        bool completed =
            await store.TryCompleteAsync(
                issued.TokenHash,
                password);

        // Assert
        Assert.That(completed, Is.False);

        await AssertPasswordAsync(
            account.Id,
            OldPassword,
            NewPassword);

        await AssertTokenStateAsync(
            issued.Id,
            false);
    }

    [TestCase("")]
    [TestCase("invalid")]
    [TestCase(" ")]
    public async Task TryCompleteAsync_InvalidTokenHash_ShouldRejectWithoutChangingAccount(
        string tokenHash)
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        IssuedResetToken issued =
            await IssueTokenAsync(account.Id);

        IPasswordResetCompletionStore store =
            GetService<IPasswordResetCompletionStore>();

        // Act
        bool completed =
            await store.TryCompleteAsync(
                tokenHash,
                NewPassword);

        // Assert
        Assert.That(completed, Is.False);

        await AssertPasswordAsync(
            account.Id,
            OldPassword,
            NewPassword);

        await AssertTokenStateAsync(
            issued.Id,
            false);
    }

    [Test]
    public async Task TryCompleteAsync_MultipleUnusedTokens_ShouldInvalidateRemainingTokens()
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        IssuedResetToken first =
            await IssueTokenAsync(account.Id);

        IssuedResetToken second =
            await IssueTokenAsync(account.Id);

        IssuedResetToken expired =
            await IssueTokenAsync(
                account.Id,
                createdMinutesAgo: 31);

        IPasswordResetCompletionStore store =
            GetService<IPasswordResetCompletionStore>();

        // Act
        bool completed =
            await store.TryCompleteAsync(
                first.TokenHash,
                NewPassword);

        bool secondCompleted =
            await store.TryCompleteAsync(
                second.TokenHash,
                AnotherPassword);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(completed, Is.True);

            Assert.That(secondCompleted, Is.False);
        });

        await AssertTokenStateAsync(
            first.Id,
            true);

        Assert.That(
            await GetAsync<PasswordResetToken>(second.Id),
            Is.Null);

        Assert.That(
            await GetAsync<PasswordResetToken>(expired.Id),
            Is.Null);

        await AssertPasswordAsync(
            account.Id,
            NewPassword,
            AnotherPassword);
    }

    [Test]
    public async Task TryCompleteAsync_PreviouslyUsedToken_ShouldPreserveConsumedHistory()
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        IssuedResetToken previous =
            await IssueTokenAsync(account.Id);

        IPasswordResetCompletionStore store =
            GetService<IPasswordResetCompletionStore>();

        bool previousCompleted =
            await store.TryCompleteAsync(
                previous.TokenHash,
                NewPassword);

        Assert.That(previousCompleted, Is.True);

        IssuedResetToken current =
            await IssueTokenAsync(account.Id);

        // Act
        bool completed =
            await store.TryCompleteAsync(
                current.TokenHash,
                AnotherPassword);

        // Assert
        Assert.That(completed, Is.True);

        await AssertTokenStateAsync(
            previous.Id,
            true);

        await AssertTokenStateAsync(
            current.Id,
            true);

        await AssertPasswordAsync(
            account.Id,
            AnotherPassword,
            NewPassword);
    }

    [TestCase(AuthLevel.Active)]
    [TestCase(AuthLevel.MfaPending)]
    public async Task TryCompleteAsync_ExistingSession_ShouldRevokeSession(
        AuthLevel authLevel)
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        IssuedResetToken issued =
            await IssueTokenAsync(account.Id);

        (string RawToken, Session Session) session =
            await SessionTestData.CreateAsync(
                Factory,
                account.Id,
                authLevel);

        IPasswordResetCompletionStore store =
            GetService<IPasswordResetCompletionStore>();

        // Act
        bool completed =
            await store.TryCompleteAsync(
                issued.TokenHash,
                NewPassword);

        // Assert
        Assert.That(completed, Is.True);

        Assert.That(
            await GetAsync<Session>(session.Session.Id),
            Has.Property(nameof(Session.RevokedAt))
                .Not.Null);

        await AssertTokenStateAsync(
            issued.Id,
            true);
    }

    [Test]
    public async Task TryCompleteAsync_PreviouslyRevokedSession_ShouldPreserveRevocationTime()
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

        await SessionTestData.RevokeAsync(
            session.Session.Id);

        Session before =
            await GetAsync<Session>(session.Session.Id)
            ?? session.Session;

        Assert.That(
            before.RevokedAt.HasValue,
            Is.True);

        IPasswordResetCompletionStore store =
            GetService<IPasswordResetCompletionStore>();

        // Act
        bool completed =
            await store.TryCompleteAsync(
                issued.TokenHash,
                NewPassword);

        // Assert
        Assert.That(completed, Is.True);

        Assert.That(
            await GetAsync<Session>(session.Session.Id),
            Has.Property(nameof(Session.RevokedAt))
                .EqualTo(before.RevokedAt));
    }

    [Test]
    public async Task TryCompleteAsync_OtherAccountExists_ShouldPreserveOtherAccountData()
    {
        // Arrange
        UserAccount owner =
            await CreateAccountAsync();

        UserAccount other =
            await CreateAccountAsync();

        IssuedResetToken ownerToken =
            await IssueTokenAsync(owner.Id);

        IssuedResetToken otherToken =
            await IssueTokenAsync(other.Id);

        (string RawToken, Session Session) ownerSession =
            await SessionTestData.CreateAsync(
                Factory,
                owner.Id);

        (string RawToken, Session Session) otherSession =
            await SessionTestData.CreateAsync(
                Factory,
                other.Id);

        IPasswordResetCompletionStore store =
            GetService<IPasswordResetCompletionStore>();

        // Act
        bool completed =
            await store.TryCompleteAsync(
                ownerToken.TokenHash,
                NewPassword);

        // Assert
        Assert.That(completed, Is.True);

        await AssertPasswordAsync(
            owner.Id,
            NewPassword,
            OldPassword);

        await AssertPasswordAsync(
            other.Id,
            OldPassword,
            NewPassword);

        await AssertTokenStateAsync(
            ownerToken.Id,
            true);

        await AssertTokenStateAsync(
            otherToken.Id,
            false);

        Assert.That(
            await GetAsync<Session>(ownerSession.Session.Id),
            Has.Property(nameof(Session.RevokedAt))
                .Not.Null);

        Assert.That(
            await GetAsync<Session>(otherSession.Session.Id),
            Has.Property(nameof(Session.RevokedAt))
                .Null);
    }

    [Test]
    public async Task TryCompleteAsync_LockedAccount_ShouldPreserveLockoutState()
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        IssuedResetToken issued =
            await IssueTokenAsync(account.Id);

        await UserTestData.LockAsync(
            Factory,
            account.Id,
            failedLogins: 3);

        UserAccount before =
            await GetAsync<UserAccount>(account.Id)
            ?? account;

        Assert.That(
            before.LockoutEnd.HasValue,
            Is.True);

        Assert.That(
            before.FailedLoginCount,
            Is.EqualTo(3));

        IPasswordResetCompletionStore store =
            GetService<IPasswordResetCompletionStore>();

        // Act
        bool completed =
            await store.TryCompleteAsync(
                issued.TokenHash,
                NewPassword);

        // Assert
        Assert.That(completed, Is.True);

        Assert.That(
            await GetAsync<UserAccount>(account.Id),
            Has.Property(nameof(UserAccount.LockoutEnd))
                .EqualTo(before.LockoutEnd)
                .And.Property(nameof(UserAccount.FailedLoginCount))
                .EqualTo(before.FailedLoginCount));

        await AssertPasswordAsync(
            account.Id,
            NewPassword,
            OldPassword);

        await AssertTokenStateAsync(
            issued.Id,
            true);
    }

    [Test]
    public async Task TryCompleteAsync_ExistingTransaction_ShouldRejectWithoutCommitting()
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

        await using IDbContextTransaction transaction =
            await db.Database.BeginTransactionAsync();

        // Act
        bool completed =
            await store.TryCompleteAsync(
                issued.TokenHash,
                NewPassword);

        // Assert
        Assert.That(completed, Is.False);

        Assert.That(
            db.Database.CurrentTransaction,
            Is.SameAs(transaction));

        await transaction.RollbackAsync();

        await AssertPasswordAsync(
            account.Id,
            OldPassword,
            NewPassword);

        await AssertTokenStateAsync(
            issued.Id,
            false);
    }

    [Test]
    public async Task TryCompleteAsync_PreCancelledRequest_ShouldPreserveDatabaseState()
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        IssuedResetToken issued =
            await IssueTokenAsync(account.Id);

        IPasswordResetCompletionStore store =
            GetService<IPasswordResetCompletionStore>();

        using CancellationTokenSource cancellation =
            new();

        cancellation.Cancel();

        // Act & Assert
        await Assert.ThrowsAsync(
            Is.InstanceOf<OperationCanceledException>(),
            async () =>
            {
                await store.TryCompleteAsync(
                    issued.TokenHash,
                    NewPassword,
                    cancellation.Token);
            });

        await AssertPasswordAsync(
            account.Id,
            OldPassword,
            NewPassword);

        await AssertTokenStateAsync(
            issued.Id,
            false);
    }
}
