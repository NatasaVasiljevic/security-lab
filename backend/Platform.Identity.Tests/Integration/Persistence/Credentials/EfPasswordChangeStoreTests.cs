using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Credentials;
using Platform.Identity.Models.Credentials;
using Platform.Identity.Models.PasswordReset;
using Platform.Identity.Persistence;
using Platform.Identity.Persistence.Credentials;
using Platform.Identity.Services.Credentials;
using Platform.Identity.Tests.Helpers;

namespace Platform.Identity.Tests.Integration.Persistence.Credentials;

[TestFixture]
[NonParallelizable]
[Category("IDN-04")]
public sealed class EfPasswordChangeStoreTests
    : PasswordChangeIntegrationTestBase
{
    [Test]
    public async Task TryChangeForSessionAsync_ValidCredentials_ShouldPersistNewPassword()
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        // Act
        PasswordChangeOutcome outcome =
            await ChangeAsync(account.Id);

        // Assert
        Assert.That(
            outcome,
            Is.EqualTo(
                PasswordChangeOutcome.Success));

        await AssertPasswordAsync(
            account.Id,
            NewPassword,
            CurrentPassword);
    }

    [Test]
    public async Task TryChangeForSessionAsync_WrongCurrentPassword_ShouldPreserveAccount()
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        Guid sessionId =
            await CreateSessionAsync(account.Id);

        Guid tokenId =
            await IssueTokenAsync(account.Id);

        // Act
        PasswordChangeOutcome outcome =
            await ChangeAsync(
                account.Id,
                "IncorrectPassword123!");

        // Assert
        Assert.That(
            outcome,
            Is.EqualTo(
                PasswordChangeOutcome.InvalidCurrentPassword));

        await AssertPasswordAsync(
            account.Id,
            CurrentPassword,
            NewPassword);

        await AssertSessionRevocationAsync(
            sessionId,
            false);

        await AssertUnusedTokenAsync(tokenId);
    }

    [TestCase("")]
    [TestCase("weak")]
    [TestCase("123456789012")]
    [TestCase("passwordpassword")]
    [TestCase("oversized")]
    public async Task TryChangeForSessionAsync_InvalidNewPassword_ShouldPreserveAllState(
        string passwordValue)
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        Guid sessionId =
            await CreateSessionAsync(account.Id);

        Guid tokenId =
            await IssueTokenAsync(account.Id);

        string password =
            passwordValue == "oversized"
                ? new string(
                    'A',
                    PasswordPolicy.MaxLength + 1)
                : passwordValue;

        // Act
        PasswordChangeOutcome outcome =
            await ChangeAsync(
                account.Id,
                CurrentPassword,
                password);

        // Assert
        Assert.That(
            outcome,
            Is.EqualTo(
                PasswordChangeOutcome.InvalidNewPassword));

        await AssertPasswordAsync(
            account.Id,
            CurrentPassword,
            NewPassword);

        await AssertSessionRevocationAsync(
            sessionId,
            false);

        await AssertUnusedTokenAsync(tokenId);
    }

    [TestCase("")]
    [TestCase("oversized")]
    public async Task TryChangeForSessionAsync_InvalidCurrentPasswordFormat_ShouldReject(
        string passwordValue)
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        string password =
            passwordValue == "oversized"
                ? new string(
                    'A',
                    CredentialVerifier.MaxPasswordLength + 1)
                : passwordValue;

        // Act
        PasswordChangeOutcome outcome =
            await ChangeAsync(
                account.Id,
                password);

        // Assert
        Assert.That(
            outcome,
            Is.EqualTo(
                PasswordChangeOutcome.InvalidCurrentPassword));

        await AssertPasswordAsync(
            account.Id,
            CurrentPassword,
            NewPassword);
    }

    [Test]
    public async Task TryChangeForSessionAsync_EmptyAccountId_ShouldReject()
    {
        // Arrange
        Guid accountId = Guid.Empty;

        // Act
        PasswordChangeOutcome outcome =
            await ChangeAsync(accountId);

        // Assert
        Assert.That(
            outcome,
            Is.EqualTo(
                PasswordChangeOutcome.NotAuthenticated));
    }

    [Test]
    public async Task TryChangeForSessionAsync_UnknownAccount_ShouldReject()
    {
        // Arrange
        Guid accountId = Guid.NewGuid();

        // Act
        PasswordChangeOutcome outcome =
            await ChangeAsync(accountId);

        // Assert
        Assert.That(
            outcome,
            Is.EqualTo(
                PasswordChangeOutcome.NotAuthenticated));
    }

    [TestCase(AccountStatus.Blocked)]
    [TestCase(AccountStatus.Archived)]
    public async Task TryChangeForSessionAsync_InactiveAccount_ShouldPreservePassword(
        AccountStatus status)
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync(status);

        // Act
        PasswordChangeOutcome outcome =
            await ChangeAsync(account.Id);

        // Assert
        Assert.That(
            outcome,
            Is.EqualTo(
                PasswordChangeOutcome.NotAuthenticated));

        await AssertPasswordAsync(
            account.Id,
            CurrentPassword,
            NewPassword);
    }

    [Test]
    public async Task TryChangeForSessionAsync_PasswordlessAccount_ShouldReject()
    {
        // Arrange
        UserAccount account =
            new(
                Guid.NewGuid(),
                $"passwordless-{Guid.NewGuid():N}@example.test");

        await InsertAsync(account);

        // Act
        PasswordChangeOutcome outcome =
            await ChangeAsync(account.Id);

        // Assert
        Assert.That(
            outcome,
            Is.EqualTo(
                PasswordChangeOutcome.InvalidCurrentPassword));

        if (await GetAsync<UserAccount>(account.Id)
            is UserAccount persistedAccount)
        {
            Assert.That(
                persistedAccount.PasswordHash,
                Is.Null);

            return;
        }

        Assert.Fail(
            "Expected passwordless account was not found.");
    }

    [Test]
    public async Task TryChangeForSessionAsync_PreviousPasswordAfterChange_ShouldBeRejected()
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        PasswordChangeOutcome firstOutcome =
            await ChangeAsync(account.Id);

        Assert.That(
            firstOutcome,
            Is.EqualTo(
                PasswordChangeOutcome.Success));

        // Act
        PasswordChangeOutcome secondOutcome =
            await ChangeAsync(
                account.Id,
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
    public async Task TryChangeForSessionAsync_UpdatedCurrentPassword_ShouldAllowNextChange()
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        PasswordChangeOutcome firstOutcome =
            await ChangeAsync(account.Id);

        Assert.That(
            firstOutcome,
            Is.EqualTo(
                PasswordChangeOutcome.Success));

        // Act
        PasswordChangeOutcome secondOutcome =
            await ChangeAsync(
                account.Id,
                NewPassword,
                AnotherPassword);

        // Assert
        Assert.That(
            secondOutcome,
            Is.EqualTo(
                PasswordChangeOutcome.Success));

        await AssertPasswordAsync(
            account.Id,
            AnotherPassword,
            NewPassword);
    }

    [Test]
    public async Task TryChangeForSessionAsync_UnusedResetTokens_ShouldDeleteThem()
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        Guid firstTokenId =
            await IssueTokenAsync(account.Id);

        Guid secondTokenId =
            await IssueTokenAsync(account.Id);

        // Act
        PasswordChangeOutcome outcome =
            await ChangeAsync(account.Id);

        // Assert
        Assert.That(
            outcome,
            Is.EqualTo(
                PasswordChangeOutcome.Success));

        Assert.That(
            await GetAsync<PasswordResetToken>(
                firstTokenId),
            Is.Null);

        Assert.That(
            await GetAsync<PasswordResetToken>(
                secondTokenId),
            Is.Null);

        await AssertPasswordAsync(
            account.Id,
            NewPassword,
            CurrentPassword);
    }

    [TestCase(AuthLevel.Active)]
    [TestCase(AuthLevel.MfaPending)]
    public async Task TryChangeForSessionAsync_ExistingSession_ShouldRevokeSession(
        AuthLevel authLevel)
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        Guid sessionId =
            await CreateSessionAsync(
                account.Id,
                authLevel);

        await AssertSessionRevocationAsync(
            sessionId,
            false);

        // Act
        PasswordChangeOutcome outcome =
            await ChangeAsync(account.Id);

        // Assert
        Assert.That(
            outcome,
            Is.EqualTo(
                PasswordChangeOutcome.Success));

        await AssertSessionRevocationAsync(
            sessionId,
            true);
    }

    [Test]
    public async Task TryChangeForSessionAsync_MultipleSessions_ShouldRevokeAll()
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        Guid firstSessionId =
            await CreateSessionAsync(
                account.Id,
                AuthLevel.Active);

        Guid secondSessionId =
            await CreateSessionAsync(
                account.Id,
                AuthLevel.MfaPending);

        // Act
        PasswordChangeOutcome outcome =
            await ChangeAsync(account.Id);

        // Assert
        Assert.That(
            outcome,
            Is.EqualTo(
                PasswordChangeOutcome.Success));

        await AssertSessionRevocationAsync(
            firstSessionId,
            true);

        await AssertSessionRevocationAsync(
            secondSessionId,
            true);
    }

    [Test]
    public async Task TryChangeForSessionAsync_OtherAccount_ShouldPreserveItsState()
    {
        // Arrange
        UserAccount owner =
            await CreateAccountAsync();

        UserAccount other =
            await CreateAccountAsync();

        Guid ownerTokenId =
            await IssueTokenAsync(owner.Id);

        Guid otherTokenId =
            await IssueTokenAsync(other.Id);

        Guid ownerSessionId =
            await CreateSessionAsync(owner.Id);

        Guid otherSessionId =
            await CreateSessionAsync(other.Id);

        // Act
        PasswordChangeOutcome outcome =
            await ChangeAsync(owner.Id);

        // Assert
        Assert.That(
            outcome,
            Is.EqualTo(
                PasswordChangeOutcome.Success));

        await AssertPasswordAsync(
            owner.Id,
            NewPassword,
            CurrentPassword);

        await AssertPasswordAsync(
            other.Id,
            CurrentPassword,
            NewPassword);

        Assert.That(
            await GetAsync<PasswordResetToken>(
                ownerTokenId),
            Is.Null);

        await AssertUnusedTokenAsync(
            otherTokenId);

        await AssertSessionRevocationAsync(
            ownerSessionId,
            true);

        await AssertSessionRevocationAsync(
            otherSessionId,
            false);
    }

    [Test]
    public async Task TryChangeForSessionAsync_ExistingTransaction_ShouldRejectWithoutCommitting()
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

        EfPasswordChangeStore store =
            CreateStore(scope.ServiceProvider);

        Guid initiatingSessionId = await CreateSessionAsync(account.Id);
        Guid sessionHandle = await GetSessionHandleAsync(initiatingSessionId);

        await using IDbContextTransaction transaction =
            await db.Database.BeginTransactionAsync();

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
                db.Database.CurrentTransaction,
                Is.SameAs(transaction));
        });

        await transaction.RollbackAsync();

        await AssertPasswordAsync(
            account.Id,
            CurrentPassword,
            NewPassword);
    }

    [Test]
    public async Task TryChangeForSessionAsync_PreCancelledRequest_ShouldPreserveState()
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        Guid tokenId =
            await IssueTokenAsync(account.Id);

        Guid sessionId =
            await CreateSessionAsync(account.Id);

        using CancellationTokenSource cancellation =
            new();

        cancellation.Cancel();

        // Act & Assert
        await Assert.ThrowsAsync(
            Is.InstanceOf<OperationCanceledException>(),
            async () =>
            {
                await ChangeAsync(
                    account.Id,
                    CurrentPassword,
                    NewPassword,
                    cancellation.Token);
            });

        await AssertPasswordAsync(
            account.Id,
            CurrentPassword,
            NewPassword);

        await AssertUnusedTokenAsync(
            tokenId);

        await AssertSessionRevocationAsync(
            sessionId,
            false);
    }

    [Test]
    public void AddIdentityModule_PasswordChangeDependencies_ShouldResolveScopedServices()
    {
        // Arrange
        using IServiceScope firstScope =
            Factory.Services.CreateScope();

        using IServiceScope secondScope =
            Factory.Services.CreateScope();

        // Act
        IPasswordChangeStore firstStore =
            firstScope.ServiceProvider
                .GetRequiredService<IPasswordChangeStore>();

        IPasswordChangeService firstService =
            firstScope.ServiceProvider
                .GetRequiredService<IPasswordChangeService>();

        IPasswordChangeStore repeatedStore =
            firstScope.ServiceProvider
                .GetRequiredService<IPasswordChangeStore>();

        IPasswordChangeService repeatedService =
            firstScope.ServiceProvider
                .GetRequiredService<IPasswordChangeService>();

        IPasswordChangeStore secondStore =
            secondScope.ServiceProvider
                .GetRequiredService<IPasswordChangeStore>();

        IPasswordChangeService secondService =
            secondScope.ServiceProvider
                .GetRequiredService<IPasswordChangeService>();

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(
                firstStore,
                Is.TypeOf<EfPasswordChangeStore>());

            Assert.That(
                firstService,
                Is.TypeOf<PasswordChangeService>());

            Assert.That(
                repeatedStore,
                Is.SameAs(firstStore));

            Assert.That(
                repeatedService,
                Is.SameAs(firstService));

            Assert.That(
                secondStore,
                Is.Not.SameAs(firstStore));

            Assert.That(
                secondService,
                Is.Not.SameAs(firstService));
        });
    }

    [Test]
    public async Task ChangePasswordForSessionAsync_ValidRequest_ShouldPersistThroughService()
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

        PasswordChangeService service =
            CreateService(scope.ServiceProvider);

        // Act
        PasswordChangeResult result =
            await service.ChangePasswordForSessionAsync(
                account.Id,
                await GetSessionHandleAsync(sessionId),
                CurrentPassword,
                NewPassword);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(
                result.Outcome,
                Is.EqualTo(
                    PasswordChangeOutcome.Success));

            Assert.That(
                result.IsSuccessful,
                Is.True);
        });

        await AssertPasswordAsync(
            account.Id,
            NewPassword,
            CurrentPassword);

        Assert.That(
            await GetAsync<PasswordResetToken>(
                tokenId),
            Is.Null);

        await AssertSessionRevocationAsync(
            sessionId,
            true);
    }
}
