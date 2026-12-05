using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Mfa;
using Platform.Identity.Models;
using Platform.Identity.Models.Mfa;
using Platform.Identity.Persistence;
using Platform.Identity.Tests.Helpers;

namespace Platform.Identity.Tests.Integration.Persistence.Mfa;

[TestFixture]
[NonParallelizable]
[Category("IDN-09")]
public sealed class BackupCodeConcurrencyTests
    : IntegrationTestBase
{
    private static readonly string FirstHash =
        new('A', 64);

    private static readonly string SecondHash =
        new('B', 64);

    private static readonly DateTimeOffset CreatedAt =
        new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset FirstConsumptionAt =
        CreatedAt.AddMinutes(1);

    private static readonly DateTimeOffset SecondConsumptionAt =
        CreatedAt.AddMinutes(2);

    private static readonly DateTimeOffset ReplacementAt =
        CreatedAt.AddMinutes(3);

    private const string Password =
        "BackupConcurrency123!";

    [TestCase(true)]
    [TestCase(false)]
    public async Task TryConsumeAsync_BlockedRequest_ShouldRespectTransactionOutcome(
        bool commitFirst)
    {
        // Arrange
        Guid userId = await CreateAccountWithCodeAsync();

        // Act
        bool secondConsumed =
            await RunConcurrentOperationAsync(
                userId,
                commitFirst,
                (services, cancellationToken) =>
                    services
                        .GetRequiredService<IBackupCodeConsumption>()
                        .TryConsumeAsync(
                            userId,
                            FirstHash,
                            SecondConsumptionAt,
                            cancellationToken));

        // Assert
        Assert.That(
            secondConsumed,
            Is.EqualTo(!commitFirst));

        BackupCodeLookupResult record =
            await ReadCodeAsync(userId, FirstHash);

        Assert.That(record.Exists, Is.True);
        Assert.That(record.IsUsed, Is.True);
        Assert.That(record.IsRevoked, Is.False);

        Assert.That(
            record.UsedAt,
            Is.EqualTo(
                commitFirst
                    ? FirstConsumptionAt
                    : SecondConsumptionAt));

        Assert.That(
            record.RevokedAt,
            Is.EqualTo(default(DateTimeOffset)));
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task TryReplaceUnusedAsync_ConcurrentConsumption_ShouldPreserveConsistentHistory(
        bool commitConsumption)
    {
        // Arrange
        Guid userId = await CreateAccountWithCodeAsync();

        bool created = BackupCodeRecord.TryCreate(
            userId,
            SecondHash,
            ReplacementAt,
            out BackupCodeRecord replacement);

        Assert.That(created, Is.True);

        BackupCodeRecord[] replacements =
        [
            replacement
        ];

        // Act
        bool replaced =
            await RunConcurrentOperationAsync(
                userId,
                commitConsumption,
                (services, cancellationToken) =>
                    services
                        .GetRequiredService<IBackupCodeStore>()
                        .TryReplaceUnusedAsync(
                            userId,
                            replacements,
                            ReplacementAt,
                            cancellationToken));

        // Assert
        Assert.That(replaced, Is.True);

        BackupCodeLookupResult original =
            await ReadCodeAsync(userId, FirstHash);

        BackupCodeLookupResult generated =
            await ReadCodeAsync(userId, SecondHash);

        Assert.That(original.Exists, Is.True);

        Assert.That(
            original.IsUsed,
            Is.EqualTo(commitConsumption));

        Assert.That(
            original.IsRevoked,
            Is.EqualTo(!commitConsumption));

        Assert.That(
            original.UsedAt,
            Is.EqualTo(
                commitConsumption
                    ? FirstConsumptionAt
                    : default(DateTimeOffset)));

        Assert.That(
            original.RevokedAt,
            Is.EqualTo(
                commitConsumption
                    ? default(DateTimeOffset)
                    : ReplacementAt));

        Assert.That(generated.Exists, Is.True);
        Assert.That(generated.IsUsed, Is.False);
        Assert.That(generated.IsRevoked, Is.False);

        Assert.That(
            generated.CreatedAt,
            Is.EqualTo(ReplacementAt));

        IBackupCodeConsumption consumer =
            GetService<IBackupCodeConsumption>();

        bool replay = await consumer.TryConsumeAsync(
            userId,
            FirstHash,
            ReplacementAt.AddMinutes(1));

        Assert.That(replay, Is.False);

        bool newCodeConsumed =
            await consumer.TryConsumeAsync(
                userId,
                SecondHash,
                ReplacementAt.AddMinutes(1));

        Assert.That(newCodeConsumed, Is.True);
    }

    [Test]
    public async Task TryConsumeAsync_CancelledBlockedRequest_ShouldPreserveUnusedCode()
    {
        // Arrange
        Guid userId = await CreateAccountWithCodeAsync();

        using CancellationTokenSource timeout =
            new(TimeSpan.FromSeconds(30));

        using CancellationTokenSource requestCancellation =
            CancellationTokenSource.CreateLinkedTokenSource(
                timeout.Token);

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

        IBackupCodeConsumption firstConsumer =
            firstScope.ServiceProvider
                .GetRequiredService<IBackupCodeConsumption>();

        IBackupCodeConsumption secondConsumer =
            secondScope.ServiceProvider
                .GetRequiredService<IBackupCodeConsumption>();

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

        PlatformIdentityDbContext observer =
            GetService<PlatformIdentityDbContext>();

        bool blocked = false;
        bool cancelled = false;

        await using (
            IDbContextTransaction transaction =
                await firstDb.Database.BeginTransactionAsync(
                    IsolationLevel.ReadCommitted,
                    timeout.Token))
        {
            bool consumed =
                await firstConsumer.TryConsumeAsync(
                    userId,
                    FirstHash,
                    FirstConsumptionAt,
                    timeout.Token);

            Assert.That(consumed, Is.True);

            // Act
            Task<bool> secondRequest =
                secondConsumer.TryConsumeAsync(
                    userId,
                    FirstHash,
                    SecondConsumptionAt,
                    requestCancellation.Token);

            try
            {
                blocked =
                    await BackupCodeConcurrencyTestData
                        .WaitForBlockedRequestAsync(
                            observer,
                            secondProcessId,
                            firstProcessId,
                            timeout.Token);

                requestCancellation.Cancel();

                cancelled =
                    await ObserveCancellationAsync(
                        secondRequest);
            }
            finally
            {
                requestCancellation.Cancel();

                await transaction.RollbackAsync(
                    CancellationToken.None);

                await ObserveCancellationAsync(
                    secondRequest);
            }
        }

        // Assert
        Assert.That(
            blocked,
            Is.True,
            "The second request must wait for the first transaction.");

        Assert.That(cancelled, Is.True);
        Assert.That(timeout.IsCancellationRequested, Is.False);

        BackupCodeLookupResult record =
            await ReadCodeAsync(userId, FirstHash);

        Assert.That(record.Exists, Is.True);
        Assert.That(record.IsUsed, Is.False);
        Assert.That(record.IsRevoked, Is.False);

        Assert.That(
            record.UsedAt,
            Is.EqualTo(default(DateTimeOffset)));

        Assert.That(
            record.RevokedAt,
            Is.EqualTo(default(DateTimeOffset)));

        IBackupCodeConsumption freshConsumer =
            GetService<IBackupCodeConsumption>();

        bool consumedAfterCancellation =
            await freshConsumer.TryConsumeAsync(
                userId,
                FirstHash,
                SecondConsumptionAt);

        Assert.That(
            consumedAfterCancellation,
            Is.True);
    }

    private static async Task<bool> RunConcurrentOperationAsync(
        Guid userId,
        bool commitFirst,
        Func<IServiceProvider, CancellationToken, Task<bool>>
            secondOperation)
    {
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

        IBackupCodeConsumption firstConsumer =
            firstScope.ServiceProvider
                .GetRequiredService<IBackupCodeConsumption>();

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

        PlatformIdentityDbContext observer =
            GetService<PlatformIdentityDbContext>();

        Task<bool> secondRequest =
            Task.FromResult(false);

        bool blocked = false;
        bool secondResult = false;

        try
        {
            await using IDbContextTransaction transaction =
                await firstDb.Database.BeginTransactionAsync(
                    IsolationLevel.ReadCommitted,
                    timeout.Token);

            bool firstConsumed =
                await firstConsumer.TryConsumeAsync(
                    userId,
                    FirstHash,
                    FirstConsumptionAt,
                    timeout.Token);

            Assert.That(firstConsumed, Is.True);

            secondRequest = secondOperation(
                secondScope.ServiceProvider,
                timeout.Token);

            blocked =
                await BackupCodeConcurrencyTestData
                    .WaitForBlockedRequestAsync(
                        observer,
                        secondProcessId,
                        firstProcessId,
                        timeout.Token);

            if (commitFirst)
            {
                await transaction.CommitAsync(
                    timeout.Token);
            }
            else
            {
                await transaction.RollbackAsync(
                    timeout.Token);
            }
        }
        finally
        {
            secondResult = await secondRequest;
        }

        Assert.That(
            blocked,
            Is.True,
            "The second operation must wait for the first transaction.");

        return secondResult;
    }

    private static async Task<bool> ObserveCancellationAsync(
        Task<bool> request)
    {
        try
        {
            await request;

            return false;
        }
        catch (OperationCanceledException)
        {
            return true;
        }
    }

    private static async Task<Guid> CreateAccountWithCodeAsync()
    {
        UserAccount account =
            await UserTestData.AddAsync(
                Factory,
                "backup-concurrency@example.com",
                Password,
                AccountStatus.Active);

        IBackupCodeStore store =
            GetService<IBackupCodeStore>();

        bool saved = await store.TrySaveAsync(
            account.Id,
            FirstHash,
            CreatedAt);

        Assert.That(saved, Is.True);

        return account.Id;
    }

    private static Task<BackupCodeLookupResult> ReadCodeAsync(
        Guid userId,
        string codeHash)
    {
        IBackupCodeStore store =
            GetService<IBackupCodeStore>();

        return store.FindAsync(
            userId,
            codeHash);
    }
}