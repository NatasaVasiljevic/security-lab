using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Platform.Identity.Entities;
using Platform.Identity.Interfaces.PasswordReset;
using Platform.Identity.Models.PasswordReset;
using Platform.Identity.Persistence;
using Platform.Identity.Tests.Helpers;

namespace Platform.Identity.Tests.Integration.Persistence.PasswordReset;

[TestFixture]
[NonParallelizable]
[Category("IDN-04")]
public sealed class PasswordResetCompletionConcurrencyTests
    : PasswordResetCompletionIntegrationTestBase
{
    [TestCase(true)]
    [TestCase(false)]
    public async Task TryCompleteAsync_ConcurrentRequests_ShouldAllowOnlyOneReset(
        bool useSameToken)
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        IssuedResetToken first =
            await IssueTokenAsync(account.Id);

        IssuedResetToken second =
            useSameToken
                ? first
                : await IssueTokenAsync(account.Id);

        using CancellationTokenSource timeout =
            new(TimeSpan.FromSeconds(30));

        await using AsyncServiceScope firstScope =
            Factory.Services.CreateAsyncScope();

        await using AsyncServiceScope secondScope =
            Factory.Services.CreateAsyncScope();

        PlatformIdentityDbContext firstDb =
            firstScope.ServiceProvider
                .GetRequiredService<PlatformIdentityDbContext>();

        PlatformIdentityDbContext secondDb =
            secondScope.ServiceProvider
                .GetRequiredService<PlatformIdentityDbContext>();

        IPasswordResetCompletionStore firstStore =
            firstScope.ServiceProvider
                .GetRequiredService<IPasswordResetCompletionStore>();

        IPasswordResetCompletionStore secondStore =
            secondScope.ServiceProvider
                .GetRequiredService<IPasswordResetCompletionStore>();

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

        Assert.That(accountLocked, Is.True);

        // Act
        Task<bool> firstTask =
            firstStore.TryCompleteAsync(
                first.TokenHash,
                NewPassword,
                timeout.Token);

        Task<bool> secondTask =
            secondStore.TryCompleteAsync(
                second.TokenHash,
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

        bool[] results =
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
                results.Count(result => result),
                Is.EqualTo(1));
        });

        string winningPassword =
            results[0]
                ? NewPassword
                : AnotherPassword;

        string losingPassword =
            results[0]
                ? AnotherPassword
                : NewPassword;

        await AssertPasswordAsync(
            account.Id,
            winningPassword,
            losingPassword);

        IssuedResetToken winningToken =
            results[0]
                ? first
                : second;

        await AssertTokenStateAsync(
            winningToken.Id,
            true);

        if (!useSameToken)
        {
            IssuedResetToken losingToken =
                results[0]
                    ? second
                    : first;

            Assert.That(
                await GetAsync<PasswordResetToken>(
                    losingToken.Id),
                Is.Null);
        }
    }
}
