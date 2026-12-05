using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.PasswordReset;
using Platform.Identity.Models.Credentials;
using Platform.Identity.Models.PasswordReset;
using Platform.Identity.Persistence;
using Platform.Identity.Persistence.Credentials;
using Platform.Identity.Tests.Helpers;

namespace Platform.Identity.Tests.Integration.Persistence.Credentials;

[TestFixture]
[NonParallelizable]
[Category("IDN-04")]
public sealed class PasswordChangeConcurrencyTests
    : PasswordChangeIntegrationTestBase
{
    [Test]
    public async Task TryChangeForSessionAsync_ConcurrentPasswordChanges_ShouldAllowOnlyOneChange()
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        Guid tokenId =
            await IssueTokenAsync(account.Id);

        Guid activeSessionId =
            await CreateSessionAsync(
                account.Id,
                AuthLevel.Active);

        Guid pendingSessionId =
            await CreateSessionAsync(
                account.Id,
                AuthLevel.MfaPending);

        Guid sessionHandle = await GetSessionHandleAsync(activeSessionId);

        using CancellationTokenSource timeout =
            new(TimeSpan.FromSeconds(30));

        await using AsyncServiceScope firstScope =
            Factory.Services.CreateAsyncScope();

        await using AsyncServiceScope secondScope =
            Factory.Services.CreateAsyncScope();

        PlatformIdentityDbContext firstDb =
            firstScope.ServiceProvider
                .GetRequiredService<
                    PlatformIdentityDbContext>();

        PlatformIdentityDbContext secondDb =
            secondScope.ServiceProvider
                .GetRequiredService<
                    PlatformIdentityDbContext>();

        EfPasswordChangeStore firstStore =
            CreateStore(firstScope.ServiceProvider);

        EfPasswordChangeStore secondStore =
            CreateStore(secondScope.ServiceProvider);

        int firstProcessId =
            await PasswordResetCompletionConcurrencyTestData
                .GetBackendProcessIdAsync(
                    firstDb,
                    timeout.Token);

        int secondProcessId =
            await PasswordResetCompletionConcurrencyTestData
                .GetBackendProcessIdAsync(
                    secondDb,
                    timeout.Token);

        Assert.That(
            firstProcessId,
            Is.Not.EqualTo(secondProcessId));

        PlatformIdentityDbContext lockingDb =
            GetService<PlatformIdentityDbContext>();

        PlatformIdentityDbContext observer =
            GetService<PlatformIdentityDbContext>();

        await using IDbContextTransaction holdingTransaction =
            await lockingDb.Database.BeginTransactionAsync(
                timeout.Token);

        bool accountLocked =
            await PasswordResetCompletionConcurrencyTestData
                .LockAccountAsync(
                    lockingDb,
                    account.Id,
                    timeout.Token);

        Assert.That(
            accountLocked,
            Is.True);

        // Act
        Task<PasswordChangeOutcome> firstTask =
            firstStore.TryChangeForSessionAsync(
                account.Id,
                sessionHandle,
                CurrentPassword,
                NewPassword,
                timeout.Token);

        Task<PasswordChangeOutcome> secondTask =
            secondStore.TryChangeForSessionAsync(
                account.Id,
                sessionHandle,
                CurrentPassword,
                AnotherPassword,
                timeout.Token);

        bool bothRequestsBlocked = false;

        try
        {
            bothRequestsBlocked =
                await PasswordResetCompletionConcurrencyTestData
                    .WaitForBlockedRequestsAsync(
                        observer,
                        firstProcessId,
                        secondProcessId,
                        timeout.Token);
        }
        finally
        {
            await holdingTransaction.RollbackAsync(
                CancellationToken.None);

            await Task.WhenAll(
                firstTask,
                secondTask);
        }

        PasswordChangeOutcome[] outcomes =
            await Task.WhenAll(
                firstTask,
                secondTask);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(
                bothRequestsBlocked,
                Is.True,
                "Both requests must wait for a PostgreSQL lock.");

            Assert.That(
                outcomes.Count(outcome =>
                    outcome == PasswordChangeOutcome.Success),
                Is.EqualTo(1));

            Assert.That(
                outcomes.Count(outcome =>
                    outcome ==
                        PasswordChangeOutcome.NotAuthenticated),
                Is.EqualTo(1));
        });

        bool firstRequestWon =
            outcomes[0] ==
                PasswordChangeOutcome.Success;

        string winningPassword =
            firstRequestWon
                ? NewPassword
                : AnotherPassword;

        string losingPassword =
            firstRequestWon
                ? AnotherPassword
                : NewPassword;

        await AssertPasswordAsync(
            account.Id,
            winningPassword,
            losingPassword);

        await AssertPasswordAsync(
            account.Id,
            winningPassword,
            CurrentPassword);

        Assert.That(
            await GetAsync<PasswordResetToken>(
                tokenId),
            Is.Null);

        await AssertSessionRevocationAsync(
            activeSessionId,
            true);

        await AssertSessionRevocationAsync(
            pendingSessionId,
            true);
    }

    [Test]
    public async Task TryChangeForSessionAsync_ConcurrentPasswordReset_ShouldAllowOnlyOneOperation()
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        Guid resetTokenId =
            await IssueTokenAsync(account.Id);

        Guid additionalTokenId =
            await IssueTokenAsync(account.Id);

        Guid activeSessionId =
            await CreateSessionAsync(
                account.Id,
                AuthLevel.Active);

        Guid pendingSessionId =
            await CreateSessionAsync(
                account.Id,
                AuthLevel.MfaPending);

        if (await GetAsync<PasswordResetToken>(resetTokenId)
            is not PasswordResetToken resetToken)
        {
            Assert.Fail(
                "Expected reset token was not found.");

            return;
        }

        Guid sessionHandle = await GetSessionHandleAsync(activeSessionId);

        using CancellationTokenSource timeout =
            new(TimeSpan.FromSeconds(30));

        await using AsyncServiceScope changeScope =
            Factory.Services.CreateAsyncScope();

        await using AsyncServiceScope resetScope =
            Factory.Services.CreateAsyncScope();

        PlatformIdentityDbContext changeDb =
            changeScope.ServiceProvider
                .GetRequiredService<
                    PlatformIdentityDbContext>();

        PlatformIdentityDbContext resetDb =
            resetScope.ServiceProvider
                .GetRequiredService<
                    PlatformIdentityDbContext>();

        EfPasswordChangeStore changeStore =
            CreateStore(changeScope.ServiceProvider);

        IPasswordResetCompletionStore resetStore =
            resetScope.ServiceProvider
                .GetRequiredService<
                    IPasswordResetCompletionStore>();

        int changeProcessId =
            await PasswordResetCompletionConcurrencyTestData
                .GetBackendProcessIdAsync(
                    changeDb,
                    timeout.Token);

        int resetProcessId =
            await PasswordResetCompletionConcurrencyTestData
                .GetBackendProcessIdAsync(
                    resetDb,
                    timeout.Token);

        Assert.That(
            changeProcessId,
            Is.Not.EqualTo(resetProcessId));

        PlatformIdentityDbContext lockingDb =
            GetService<PlatformIdentityDbContext>();

        PlatformIdentityDbContext observer =
            GetService<PlatformIdentityDbContext>();

        await using IDbContextTransaction holdingTransaction =
            await lockingDb.Database.BeginTransactionAsync(
                timeout.Token);

        bool accountLocked =
            await PasswordResetCompletionConcurrencyTestData
                .LockAccountAsync(
                    lockingDb,
                    account.Id,
                    timeout.Token);

        Assert.That(
            accountLocked,
            Is.True);

        // Act
        Task<PasswordChangeOutcome> changeTask =
            changeStore.TryChangeForSessionAsync(
                account.Id,
                sessionHandle,
                CurrentPassword,
                NewPassword,
                timeout.Token);

        Task<bool> resetTask =
            resetStore.TryCompleteAsync(
                resetToken.TokenHash,
                AnotherPassword,
                timeout.Token);

        bool bothRequestsBlocked = false;

        try
        {
            bothRequestsBlocked =
                await PasswordResetCompletionConcurrencyTestData
                    .WaitForBlockedRequestsAsync(
                        observer,
                        changeProcessId,
                        resetProcessId,
                        timeout.Token);
        }
        finally
        {
            await holdingTransaction.RollbackAsync(
                CancellationToken.None);

            await Task.WhenAll(
                changeTask,
                resetTask);
        }

        PasswordChangeOutcome changeOutcome =
            await changeTask;

        bool resetCompleted =
            await resetTask;

        bool changeCompleted =
            changeOutcome ==
                PasswordChangeOutcome.Success;

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(
                bothRequestsBlocked,
                Is.True,
                "Both operations must wait for a PostgreSQL lock.");

            Assert.That(
                changeCompleted ^ resetCompleted,
                Is.True,
                "Exactly one operation must succeed.");
        });

        if (changeCompleted)
        {
            Assert.That(
                resetCompleted,
                Is.False);

            await AssertPasswordAsync(
                account.Id,
                NewPassword,
                AnotherPassword);

            await AssertPasswordAsync(
                account.Id,
                NewPassword,
                CurrentPassword);

            Assert.That(
                await GetAsync<PasswordResetToken>(
                    resetTokenId),
                Is.Null);
        }
        else
        {
            Assert.That(
                changeOutcome,
                Is.EqualTo(
                    PasswordChangeOutcome.NotAuthenticated));

            Assert.That(
                resetCompleted,
                Is.True);

            await AssertPasswordAsync(
                account.Id,
                AnotherPassword,
                NewPassword);

            await AssertPasswordAsync(
                account.Id,
                AnotherPassword,
                CurrentPassword);

            if (await GetAsync<PasswordResetToken>(resetTokenId)
                is not PasswordResetToken consumedToken)
            {
                Assert.Fail(
                    "Consumed reset token history was not preserved.");

                return;
            }

            Assert.Multiple(() =>
            {
                Assert.That(
                    consumedToken.IsUsed,
                    Is.True);

                Assert.That(
                    consumedToken.IsValid(),
                    Is.True);

                Assert.That(
                    consumedToken.UsedAt,
                    Is.Not.EqualTo(default(DateTimeOffset)));
            });
        }

        Assert.That(
            await GetAsync<PasswordResetToken>(
                additionalTokenId),
            Is.Null);

        await AssertSessionRevocationAsync(
            activeSessionId,
            true);

        await AssertSessionRevocationAsync(
            pendingSessionId,
            true);
    }
}
