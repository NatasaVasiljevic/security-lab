using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using NUnit.Framework;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Mfa;
using Platform.Identity.Models;
using Platform.Identity.Models.Mfa;
using Platform.Identity.Persistence;
using Platform.Identity.Persistence.Mfa;
using Platform.Identity.Tests.Helpers;

namespace Platform.Identity.Tests.Integration.Persistence.Mfa;

[TestFixture]
[NonParallelizable]
[Category("IDN-09")]
public sealed class EfBackupCodeStoreTests
    : IntegrationTestBase
{
    private static readonly string FirstHash =
        new('A', 64);

    private static readonly string SecondHash =
        new('B', 64);

    private static readonly string ThirdHash =
        new('C', 64);

    private static readonly DateTimeOffset CreatedAt =
        new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset ConsumedAt =
        CreatedAt.AddMinutes(1);

    private const string Password =
        "BackupTest123!";

    private static Task<UserAccount> CreateAccountAsync(
        string email = "backup@example.com",
        AccountStatus status = AccountStatus.Active)
    {
        return UserTestData.AddAsync(
            Factory,
            email,
            Password,
            status);
    }

    private static BackupCodeRecord CreateRecord(
        Guid userId,
        string codeHash)
    {
        bool created = BackupCodeRecord.TryCreate(
            userId,
            codeHash,
            CreatedAt,
            out BackupCodeRecord record);

        Assert.That(created, Is.True);

        return record;
    }

    private static async Task SaveCodeAsync(
        Guid userId,
        string codeHash)
    {
        IBackupCodeStore store =
            GetService<IBackupCodeStore>();

        bool saved = await store.TrySaveAsync(
            userId,
            codeHash,
            CreatedAt);

        Assert.That(saved, Is.True);
    }

    [Test]
    public async Task TrySaveAsync_ValidCode_ShouldPersistRecord()
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        IBackupCodeStore store =
            GetService<IBackupCodeStore>();

        // Act
        bool saved = await store.TrySaveAsync(
            account.Id,
            FirstHash,
            CreatedAt);

        // Assert
        Assert.That(saved, Is.True);

        IBackupCodeStore reader =
            GetService<IBackupCodeStore>();

        BackupCodeLookupResult record =
            await reader.FindAsync(
                account.Id,
                FirstHash);

        Assert.That(record.Exists, Is.True);
        Assert.That(record.IsUsed, Is.False);
        Assert.That(record.IsRevoked, Is.False);

        Assert.That(
            record.CreatedAt,
            Is.EqualTo(CreatedAt));

        Assert.That(
            record.UsedAt,
            Is.EqualTo(default(DateTimeOffset)));

        Assert.That(
            record.RevokedAt,
            Is.EqualTo(default(DateTimeOffset)));
    }

    [Test]
    public async Task TrySaveAsync_DuplicateHash_ShouldRejectDuplicate()
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        await SaveCodeAsync(
            account.Id,
            FirstHash);

        IBackupCodeStore store =
            GetService<IBackupCodeStore>();

        // Act
        bool saved = await store.TrySaveAsync(
            account.Id,
            FirstHash,
            CreatedAt.AddMinutes(5));

        // Assert
        Assert.That(saved, Is.False);

        BackupCodeLookupResult record =
            await store.FindAsync(
                account.Id,
                FirstHash);

        Assert.That(record.Exists, Is.True);
        Assert.That(record.IsUsed, Is.False);
        Assert.That(record.IsRevoked, Is.False);

        Assert.That(
            record.CreatedAt,
            Is.EqualTo(CreatedAt));
    }

    [Test]
    public async Task TrySaveAsync_UnknownAccount_ShouldRejectCode()
    {
        // Arrange
        Guid unknownAccount = Guid.NewGuid();

        IBackupCodeStore store =
            GetService<IBackupCodeStore>();

        // Act
        bool saved = await store.TrySaveAsync(
            unknownAccount,
            FirstHash,
            CreatedAt);

        // Assert
        Assert.That(saved, Is.False);

        BackupCodeLookupResult record =
            await store.FindAsync(
                unknownAccount,
                FirstHash);

        Assert.That(record.Exists, Is.False);
    }

    [Test]
    public async Task TrySaveAsync_EmptyAccountId_ShouldRejectCode()
    {
        // Arrange
        IBackupCodeStore store =
            GetService<IBackupCodeStore>();

        // Act
        bool saved = await store.TrySaveAsync(
            Guid.Empty,
            FirstHash,
            CreatedAt);

        // Assert
        Assert.That(saved, Is.False);
    }

    [TestCase("")]
    [TestCase("invalid")]
    [TestCase("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    [TestCase("ZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZ")]
    public async Task TrySaveAsync_InvalidHash_ShouldRejectCode(
        string invalidHash)
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        IBackupCodeStore store =
            GetService<IBackupCodeStore>();

        // Act
        bool saved = await store.TrySaveAsync(
            account.Id,
            invalidHash,
            CreatedAt);

        // Assert
        Assert.That(saved, Is.False);
    }

    [Test]
    public async Task TrySaveAsync_InvalidTimestamp_ShouldRejectCode()
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        IBackupCodeStore store =
            GetService<IBackupCodeStore>();

        // Act
        bool saved = await store.TrySaveAsync(
            account.Id,
            FirstHash,
            default);

        // Assert
        Assert.That(saved, Is.False);
    }

    [Test]
    public async Task TryConsumeAsync_UnusedCode_ShouldConsumeCode()
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        await SaveCodeAsync(
            account.Id,
            FirstHash);

        IBackupCodeConsumption consumption =
            GetService<IBackupCodeConsumption>();

        // Act
        bool consumed =
            await consumption.TryConsumeAsync(
                account.Id,
                FirstHash,
                ConsumedAt);

        // Assert
        Assert.That(consumed, Is.True);

        IBackupCodeStore reader =
            GetService<IBackupCodeStore>();

        BackupCodeLookupResult record =
            await reader.FindAsync(
                account.Id,
                FirstHash);

        Assert.That(record.Exists, Is.True);
        Assert.That(record.IsUsed, Is.True);
        Assert.That(record.IsRevoked, Is.False);

        Assert.That(
            record.UsedAt,
            Is.EqualTo(ConsumedAt));

        Assert.That(
            record.RevokedAt,
            Is.EqualTo(default(DateTimeOffset)));
    }

    [Test]
    public async Task TryConsumeAsync_AlreadyUsedCode_ShouldRejectReplay()
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        await SaveCodeAsync(
            account.Id,
            FirstHash);

        IBackupCodeConsumption firstConsumer =
            GetService<IBackupCodeConsumption>();

        bool firstConsumption =
            await firstConsumer.TryConsumeAsync(
                account.Id,
                FirstHash,
                ConsumedAt);

        Assert.That(firstConsumption, Is.True);

        IBackupCodeConsumption secondConsumer =
            GetService<IBackupCodeConsumption>();

        // Act
        bool replay =
            await secondConsumer.TryConsumeAsync(
                account.Id,
                FirstHash,
                ConsumedAt.AddMinutes(1));

        // Assert
        Assert.That(replay, Is.False);

        IBackupCodeStore reader =
            GetService<IBackupCodeStore>();

        BackupCodeLookupResult record =
            await reader.FindAsync(
                account.Id,
                FirstHash);

        Assert.That(record.IsUsed, Is.True);
        Assert.That(record.IsRevoked, Is.False);

        Assert.That(
            record.UsedAt,
            Is.EqualTo(ConsumedAt));
    }

    [Test]
    public async Task TryConsumeAsync_OtherAccountCode_ShouldRejectConsumption()
    {
        // Arrange
        UserAccount owner =
            await CreateAccountAsync(
                "owner@example.com");

        UserAccount otherAccount =
            await CreateAccountAsync(
                "other@example.com");

        await SaveCodeAsync(
            owner.Id,
            FirstHash);

        IBackupCodeConsumption consumption =
            GetService<IBackupCodeConsumption>();

        // Act
        bool consumed =
            await consumption.TryConsumeAsync(
                otherAccount.Id,
                FirstHash,
                ConsumedAt);

        // Assert
        Assert.That(consumed, Is.False);

        IBackupCodeStore reader =
            GetService<IBackupCodeStore>();

        BackupCodeLookupResult ownerRecord =
            await reader.FindAsync(
                owner.Id,
                FirstHash);

        BackupCodeLookupResult otherRecord =
            await reader.FindAsync(
                otherAccount.Id,
                FirstHash);

        Assert.That(ownerRecord.Exists, Is.True);
        Assert.That(ownerRecord.IsUsed, Is.False);
        Assert.That(ownerRecord.IsRevoked, Is.False);
        Assert.That(otherRecord.Exists, Is.False);
    }

    [Test]
    public async Task TryConsumeAsync_FutureCreatedCode_ShouldRejectConsumption()
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        await SaveCodeAsync(
            account.Id,
            FirstHash);

        IBackupCodeConsumption consumption =
            GetService<IBackupCodeConsumption>();

        // Act
        bool consumed =
            await consumption.TryConsumeAsync(
                account.Id,
                FirstHash,
                CreatedAt.AddMinutes(-1));

        // Assert
        Assert.That(consumed, Is.False);

        IBackupCodeStore reader =
            GetService<IBackupCodeStore>();

        BackupCodeLookupResult record =
            await reader.FindAsync(
                account.Id,
                FirstHash);

        Assert.That(record.IsUsed, Is.False);
        Assert.That(record.IsRevoked, Is.False);
    }

    [Test]
    public async Task TryReplaceUnusedAsync_ExistingCollection_ShouldInvalidateOldCodes()
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        await SaveCodeAsync(
            account.Id,
            FirstHash);

        BackupCodeRecord[] replacement =
        [
            CreateRecord(account.Id, SecondHash),
            CreateRecord(account.Id, ThirdHash)
        ];

        IBackupCodeStore store =
            GetService<IBackupCodeStore>();

        // Act
        bool replaced =
            await store.TryReplaceUnusedAsync(
                account.Id,
                replacement,
                CreatedAt);

        // Assert
        Assert.That(replaced, Is.True);

        IBackupCodeStore reader =
            GetService<IBackupCodeStore>();

        BackupCodeLookupResult oldRecord =
            await reader.FindAsync(
                account.Id,
                FirstHash);

        BackupCodeLookupResult firstNewRecord =
            await reader.FindAsync(
                account.Id,
                SecondHash);

        BackupCodeLookupResult secondNewRecord =
            await reader.FindAsync(
                account.Id,
                ThirdHash);

        Assert.That(oldRecord.Exists, Is.True);
        Assert.That(oldRecord.IsRevoked, Is.True);
        Assert.That(oldRecord.IsUsed, Is.False);

        Assert.That(
            oldRecord.RevokedAt,
            Is.EqualTo(CreatedAt));

        Assert.That(
            oldRecord.UsedAt,
            Is.EqualTo(default(DateTimeOffset)));

        Assert.That(firstNewRecord.Exists, Is.True);
        Assert.That(secondNewRecord.Exists, Is.True);

        Assert.That(firstNewRecord.IsUsed, Is.False);
        Assert.That(secondNewRecord.IsUsed, Is.False);

        Assert.That(firstNewRecord.IsRevoked, Is.False);
        Assert.That(secondNewRecord.IsRevoked, Is.False);
    }

    [Test]
    public async Task TryReplaceUnusedAsync_ConsumedHistory_ShouldPreserveUsedRecords()
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        await SaveCodeAsync(
            account.Id,
            FirstHash);

        await SaveCodeAsync(
            account.Id,
            SecondHash);

        IBackupCodeConsumption consumption =
            GetService<IBackupCodeConsumption>();

        bool consumed =
            await consumption.TryConsumeAsync(
                account.Id,
                FirstHash,
                ConsumedAt);

        Assert.That(consumed, Is.True);

        BackupCodeRecord[] replacement =
        [
            CreateRecord(account.Id, ThirdHash)
        ];

        IBackupCodeStore store =
            GetService<IBackupCodeStore>();

        // Act
        bool replaced =
            await store.TryReplaceUnusedAsync(
                account.Id,
                replacement,
                CreatedAt);

        // Assert
        Assert.That(replaced, Is.True);

        IBackupCodeStore reader =
            GetService<IBackupCodeStore>();

        BackupCodeLookupResult usedRecord =
            await reader.FindAsync(
                account.Id,
                FirstHash);

        BackupCodeLookupResult invalidatedRecord =
            await reader.FindAsync(
                account.Id,
                SecondHash);

        BackupCodeLookupResult newRecord =
            await reader.FindAsync(
                account.Id,
                ThirdHash);

        Assert.That(usedRecord.Exists, Is.True);
        Assert.That(usedRecord.IsUsed, Is.True);
        Assert.That(usedRecord.IsRevoked, Is.False);

        Assert.That(
            usedRecord.UsedAt,
            Is.EqualTo(ConsumedAt));

        Assert.That(invalidatedRecord.Exists, Is.True);
        Assert.That(invalidatedRecord.IsRevoked, Is.True);
        Assert.That(invalidatedRecord.IsUsed, Is.False);

        Assert.That(
            invalidatedRecord.RevokedAt,
            Is.EqualTo(CreatedAt));

        Assert.That(newRecord.Exists, Is.True);
        Assert.That(newRecord.IsUsed, Is.False);
        Assert.That(newRecord.IsRevoked, Is.False);
    }

    [Test]
    public async Task TryReplaceUnusedAsync_DuplicateHashes_ShouldPreserveExistingCollection()
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        await SaveCodeAsync(
            account.Id,
            FirstHash);

        BackupCodeRecord[] replacement =
        [
            CreateRecord(account.Id, SecondHash),
            CreateRecord(account.Id, SecondHash)
        ];

        IBackupCodeStore store =
            GetService<IBackupCodeStore>();

        // Act
        bool replaced =
            await store.TryReplaceUnusedAsync(
                account.Id,
                replacement,
                CreatedAt);

        // Assert
        Assert.That(replaced, Is.False);

        BackupCodeLookupResult existingRecord =
            await store.FindAsync(
                account.Id,
                FirstHash);

        BackupCodeLookupResult rejectedRecord =
            await store.FindAsync(
                account.Id,
                SecondHash);

        Assert.That(existingRecord.Exists, Is.True);
        Assert.That(existingRecord.IsUsed, Is.False);
        Assert.That(existingRecord.IsRevoked, Is.False);
        Assert.That(rejectedRecord.Exists, Is.False);
    }

    [Test]
    public async Task TryReplaceUnusedAsync_OtherAccountRecord_ShouldRejectReplacement()
    {
        // Arrange
        UserAccount owner =
            await CreateAccountAsync(
                "owner@example.com");

        UserAccount otherAccount =
            await CreateAccountAsync(
                "other@example.com");

        await SaveCodeAsync(
            owner.Id,
            FirstHash);

        BackupCodeRecord[] replacement =
        [
            CreateRecord(
                otherAccount.Id,
                SecondHash)
        ];

        IBackupCodeStore store =
            GetService<IBackupCodeStore>();

        // Act
        bool replaced =
            await store.TryReplaceUnusedAsync(
                owner.Id,
                replacement,
                CreatedAt);

        // Assert
        Assert.That(replaced, Is.False);

        BackupCodeLookupResult existingRecord =
            await store.FindAsync(
                owner.Id,
                FirstHash);

        BackupCodeLookupResult rejectedRecord =
            await store.FindAsync(
                otherAccount.Id,
                SecondHash);

        Assert.That(existingRecord.Exists, Is.True);
        Assert.That(existingRecord.IsUsed, Is.False);
        Assert.That(existingRecord.IsRevoked, Is.False);
        Assert.That(rejectedRecord.Exists, Is.False);
    }

    [Test]
    public async Task TryReplaceUnusedAsync_OtherAccountCollection_ShouldRemainUnchanged()
    {
        // Arrange
        UserAccount owner =
            await CreateAccountAsync(
                "owner@example.com");

        UserAccount otherAccount =
            await CreateAccountAsync(
                "other@example.com");

        await SaveCodeAsync(
            owner.Id,
            FirstHash);

        await SaveCodeAsync(
            otherAccount.Id,
            FirstHash);

        BackupCodeRecord[] replacement =
        [
            CreateRecord(owner.Id, SecondHash)
        ];

        IBackupCodeStore store =
            GetService<IBackupCodeStore>();

        // Act
        bool replaced =
            await store.TryReplaceUnusedAsync(
                owner.Id,
                replacement,
                CreatedAt);

        // Assert
        Assert.That(replaced, Is.True);

        BackupCodeLookupResult otherRecord =
            await store.FindAsync(
                otherAccount.Id,
                FirstHash);

        BackupCodeLookupResult ownerOldRecord =
            await store.FindAsync(
                owner.Id,
                FirstHash);

        BackupCodeLookupResult ownerNewRecord =
            await store.FindAsync(
                owner.Id,
                SecondHash);

        Assert.That(otherRecord.Exists, Is.True);
        Assert.That(otherRecord.IsUsed, Is.False);
        Assert.That(otherRecord.IsRevoked, Is.False);

        Assert.That(ownerOldRecord.Exists, Is.True);
        Assert.That(ownerOldRecord.IsRevoked, Is.True);
        Assert.That(ownerOldRecord.IsUsed, Is.False);

        Assert.That(
            ownerOldRecord.RevokedAt,
            Is.EqualTo(CreatedAt));

        Assert.That(ownerNewRecord.Exists, Is.True);
        Assert.That(ownerNewRecord.IsUsed, Is.False);
        Assert.That(ownerNewRecord.IsRevoked, Is.False);
    }

    [Test]
    public async Task TryConsumeAsync_RolledBackTransaction_ShouldLeaveCodeUnused()
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        await SaveCodeAsync(
            account.Id,
            FirstHash);

        await using AsyncServiceScope scope =
            Factory.Services.CreateAsyncScope();

        PlatformIdentityDbContext db =
            scope.ServiceProvider
                .GetRequiredService<PlatformIdentityDbContext>();

        IBackupCodeConsumption consumption =
            scope.ServiceProvider
                .GetRequiredService<IBackupCodeConsumption>();

        // Act
        bool consumed;

        await using (
            IDbContextTransaction transaction =
                await db.Database.BeginTransactionAsync())
        {
            consumed =
                await consumption.TryConsumeAsync(
                    account.Id,
                    FirstHash,
                    ConsumedAt);

            await transaction.RollbackAsync();
        }

        // Assert
        Assert.That(consumed, Is.True);

        IBackupCodeStore reader =
            GetService<IBackupCodeStore>();

        BackupCodeLookupResult record =
            await reader.FindAsync(
                account.Id,
                FirstHash);

        Assert.That(record.Exists, Is.True);
        Assert.That(record.IsUsed, Is.False);
        Assert.That(record.IsRevoked, Is.False);

        Assert.That(
            record.UsedAt,
            Is.EqualTo(default(DateTimeOffset)));

        Assert.That(
            record.RevokedAt,
            Is.EqualTo(default(DateTimeOffset)));
    }

    [Test]
    public async Task TryConsumeAsync_ConcurrentRequests_ShouldConsumeExactlyOnce()
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        await SaveCodeAsync(
            account.Id,
            FirstHash);

        IBackupCodeConsumption firstConsumer =
            GetService<IBackupCodeConsumption>();

        IBackupCodeConsumption secondConsumer =
            GetService<IBackupCodeConsumption>();

        using CancellationTokenSource timeout =
            new(TimeSpan.FromSeconds(30));

        // Act
        Task<bool> firstRequest =
            firstConsumer.TryConsumeAsync(
                account.Id,
                FirstHash,
                ConsumedAt,
                timeout.Token);

        Task<bool> secondRequest =
            secondConsumer.TryConsumeAsync(
                account.Id,
                FirstHash,
                ConsumedAt,
                timeout.Token);

        bool[] results =
            await Task.WhenAll(
                firstRequest,
                secondRequest);

        // Assert
        Assert.That(
            results.Count(result => result),
            Is.EqualTo(1));

        IBackupCodeStore reader =
            GetService<IBackupCodeStore>();

        BackupCodeLookupResult record =
            await reader.FindAsync(
                account.Id,
                FirstHash);

        Assert.That(record.Exists, Is.True);
        Assert.That(record.IsUsed, Is.True);
        Assert.That(record.IsRevoked, Is.False);

        Assert.That(
            record.UsedAt,
            Is.EqualTo(ConsumedAt));
    }

    [Test]
    public void AddIdentityModule_BackupCodeDependencies_ShouldResolveSharedScopedStore()
    {
        // Arrange
        using IServiceScope firstScope =
            Factory.Services.CreateScope();

        using IServiceScope secondScope =
            Factory.Services.CreateScope();

        // Act
        IBackupCodeStore firstStore =
            firstScope.ServiceProvider
                .GetRequiredService<IBackupCodeStore>();

        IBackupCodeConsumption firstConsumption =
            firstScope.ServiceProvider
                .GetRequiredService<IBackupCodeConsumption>();

        IBackupCodeStore secondStore =
            secondScope.ServiceProvider
                .GetRequiredService<IBackupCodeStore>();

        IBackupCodeGenerationService generation =
            firstScope.ServiceProvider
                .GetRequiredService<IBackupCodeGenerationService>();

        IBackupCodeRedemptionService redemption =
            firstScope.ServiceProvider
                .GetRequiredService<IBackupCodeRedemptionService>();

        // Assert
        Assert.That(
            firstStore,
            Is.TypeOf<EfBackupCodeStore>());

        Assert.That(
            firstConsumption,
            Is.SameAs(firstStore));

        Assert.That(
            secondStore,
            Is.Not.SameAs(firstStore));

        Assert.That(generation, Is.Not.Null);
        Assert.That(redemption, Is.Not.Null);
    }

    [Test]
    public async Task TryConsumeAsync_RevokedCode_ShouldRejectConsumption()
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        await SaveCodeAsync(
            account.Id,
            FirstHash);

        IBackupCodeStore store =
            GetService<IBackupCodeStore>();

        BackupCodeRecord[] replacement =
        [
            CreateRecord(account.Id, SecondHash)
        ];

        bool replaced =
            await store.TryReplaceUnusedAsync(
                account.Id,
                replacement,
                CreatedAt);

        Assert.That(replaced, Is.True);

        IBackupCodeConsumption consumption =
            GetService<IBackupCodeConsumption>();

        // Act
        bool consumed =
            await consumption.TryConsumeAsync(
                account.Id,
                FirstHash,
                ConsumedAt);

        // Assert
        Assert.That(consumed, Is.False);

        IBackupCodeStore reader =
            GetService<IBackupCodeStore>();

        BackupCodeLookupResult record =
            await reader.FindAsync(
                account.Id,
                FirstHash);

        Assert.That(record.Exists, Is.True);
        Assert.That(record.IsRevoked, Is.True);
        Assert.That(record.IsUsed, Is.False);

        Assert.That(
            record.RevokedAt,
            Is.EqualTo(CreatedAt));

        Assert.That(
            record.UsedAt,
            Is.EqualTo(default(DateTimeOffset)));
    }

    [Test]
    public async Task TryReplaceUnusedAsync_PreviouslyRevokedHash_ShouldRejectReissue()
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        await SaveCodeAsync(
            account.Id,
            FirstHash);

        IBackupCodeStore store =
            GetService<IBackupCodeStore>();

        BackupCodeRecord[] firstReplacement =
        [
            CreateRecord(account.Id, SecondHash)
        ];

        bool firstReplaced =
            await store.TryReplaceUnusedAsync(
                account.Id,
                firstReplacement,
                CreatedAt);

        Assert.That(firstReplaced, Is.True);

        BackupCodeRecord[] secondReplacement =
        [
            CreateRecord(account.Id, FirstHash)
        ];

        // Act
        bool secondReplaced =
            await store.TryReplaceUnusedAsync(
                account.Id,
                secondReplacement,
                CreatedAt);

        // Assert
        Assert.That(secondReplaced, Is.False);

        IBackupCodeStore reader =
            GetService<IBackupCodeStore>();

        BackupCodeLookupResult revokedRecord =
            await reader.FindAsync(
                account.Id,
                FirstHash);

        BackupCodeLookupResult activeRecord =
            await reader.FindAsync(
                account.Id,
                SecondHash);

        Assert.That(revokedRecord.Exists, Is.True);
        Assert.That(revokedRecord.IsRevoked, Is.True);
        Assert.That(revokedRecord.IsUsed, Is.False);

        Assert.That(
            revokedRecord.RevokedAt,
            Is.EqualTo(CreatedAt));

        Assert.That(activeRecord.Exists, Is.True);
        Assert.That(activeRecord.IsUsed, Is.False);
        Assert.That(activeRecord.IsRevoked, Is.False);
    }

    [Test]
    public async Task TryReplaceUnusedAsync_StaleTimestamp_ShouldPreserveExistingCollection()
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        IBackupCodeStore store =
            GetService<IBackupCodeStore>();

        bool saved =
            await store.TrySaveAsync(
                account.Id,
                FirstHash,
                ConsumedAt);

        Assert.That(saved, Is.True);

        BackupCodeRecord[] replacement =
        [
            CreateRecord(account.Id, SecondHash)
        ];

        // Act
        bool replaced =
            await store.TryReplaceUnusedAsync(
                account.Id,
                replacement,
                CreatedAt);

        // Assert
        Assert.That(replaced, Is.False);

        IBackupCodeStore reader =
            GetService<IBackupCodeStore>();

        BackupCodeLookupResult existingRecord =
            await reader.FindAsync(
                account.Id,
                FirstHash);

        BackupCodeLookupResult rejectedRecord =
            await reader.FindAsync(
                account.Id,
                SecondHash);

        Assert.That(existingRecord.Exists, Is.True);
        Assert.That(existingRecord.IsUsed, Is.False);
        Assert.That(existingRecord.IsRevoked, Is.False);

        Assert.That(
            existingRecord.CreatedAt,
            Is.EqualTo(ConsumedAt));

        Assert.That(rejectedRecord.Exists, Is.False);
    }

    private static Task InsertConflictingRecordAsync(
        Guid userId,
        Guid recordId,
        string codeHash)
    {
        BackupCodeStorageEntry entry = new(
            recordId,
            userId,
            codeHash,
            CreatedAt);

        return InsertAsync(entry);
    }

    [Test]
    public async Task TryReplaceUnusedAsync_InsertConflict_ShouldRollbackEntireReplacement()
    {
        // Arrange
        UserAccount owner = await CreateAccountAsync("owner@example.com");
        UserAccount otherAccount = await CreateAccountAsync("other@example.com");
        await SaveCodeAsync(owner.Id, FirstHash);

        BackupCodeRecord firstNewRecord = CreateRecord(owner.Id, SecondHash);
        BackupCodeRecord conflictingRecord = CreateRecord(owner.Id, ThirdHash);
        await InsertConflictingRecordAsync(
            otherAccount.Id, conflictingRecord.Id, ThirdHash);

        BackupCodeRecord[] replacement = [firstNewRecord, conflictingRecord];
        IBackupCodeStore store = GetService<IBackupCodeStore>();

        // Act
        bool replaced = await store.TryReplaceUnusedAsync(
            owner.Id, replacement, CreatedAt);

        // Assert
        Assert.That(replaced, Is.False);
        IBackupCodeStore reader = GetService<IBackupCodeStore>();
        BackupCodeLookupResult existingRecord = await reader.FindAsync(owner.Id, FirstHash);
        BackupCodeLookupResult rolledBackRecord = await reader.FindAsync(owner.Id, SecondHash);
        BackupCodeLookupResult rejectedRecord = await reader.FindAsync(owner.Id, ThirdHash);
        BackupCodeLookupResult otherAccountRecord = await reader.FindAsync(otherAccount.Id, ThirdHash);

        Assert.That(existingRecord.Exists, Is.True);
        Assert.That(existingRecord.IsUsed, Is.False);
        Assert.That(existingRecord.IsRevoked, Is.False);
        Assert.That(existingRecord.RevokedAt, Is.EqualTo(default(DateTimeOffset)));
        Assert.That(rolledBackRecord.Exists, Is.False);
        Assert.That(rejectedRecord.Exists, Is.False);
        Assert.That(otherAccountRecord.Exists, Is.True);
        Assert.That(otherAccountRecord.IsUsed, Is.False);
        Assert.That(otherAccountRecord.IsRevoked, Is.False);
    }

    [Test]
    public async Task TryReplaceUnusedAsync_PreviouslyConsumedHash_ShouldRejectReissue()
    {
        // Arrange
        UserAccount account = await CreateAccountAsync();
        await SaveCodeAsync(account.Id, FirstHash);
        await SaveCodeAsync(account.Id, SecondHash);

        IBackupCodeConsumption consumption = GetService<IBackupCodeConsumption>();
        bool consumed = await consumption.TryConsumeAsync(account.Id, FirstHash, ConsumedAt);
        Assert.That(consumed, Is.True);

        BackupCodeRecord[] replacement =
        [
            CreateRecord(account.Id, FirstHash),
            CreateRecord(account.Id, ThirdHash)
        ];
        IBackupCodeStore store = GetService<IBackupCodeStore>();

        // Act
        bool replaced = await store.TryReplaceUnusedAsync(account.Id, replacement, CreatedAt);

        // Assert
        Assert.That(replaced, Is.False);
        IBackupCodeStore reader = GetService<IBackupCodeStore>();
        BackupCodeLookupResult usedRecord = await reader.FindAsync(account.Id, FirstHash);
        BackupCodeLookupResult activeRecord = await reader.FindAsync(account.Id, SecondHash);
        BackupCodeLookupResult rejectedRecord = await reader.FindAsync(account.Id, ThirdHash);

        Assert.That(usedRecord.Exists, Is.True);
        Assert.That(usedRecord.IsUsed, Is.True);
        Assert.That(usedRecord.IsRevoked, Is.False);
        Assert.That(usedRecord.UsedAt, Is.EqualTo(ConsumedAt));
        Assert.That(activeRecord.Exists, Is.True);
        Assert.That(activeRecord.IsUsed, Is.False);
        Assert.That(activeRecord.IsRevoked, Is.False);
        Assert.That(rejectedRecord.Exists, Is.False);
    }

    [Test]
    public async Task TryConsumeAsync_UncommittedConsumption_ShouldRejectSecondRequestAfterCommit()
    {
        // Arrange
        UserAccount account = await CreateAccountAsync();
        await SaveCodeAsync(account.Id, FirstHash);

        await using AsyncServiceScope firstScope = Factory.Services.CreateAsyncScope();
        await using AsyncServiceScope secondScope = Factory.Services.CreateAsyncScope();
        PlatformIdentityDbContext firstDb = firstScope.ServiceProvider
            .GetRequiredService<PlatformIdentityDbContext>();
        IBackupCodeConsumption firstConsumer = firstScope.ServiceProvider
            .GetRequiredService<IBackupCodeConsumption>();
        IBackupCodeConsumption secondConsumer = secondScope.ServiceProvider
            .GetRequiredService<IBackupCodeConsumption>();

        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(30));
        Task<bool> secondRequest = Task.FromResult(false);
        bool secondConsumed;
        try
        {
            await using IDbContextTransaction transaction = await firstDb.Database
                .BeginTransactionAsync(timeout.Token);
            bool firstConsumed = await firstConsumer.TryConsumeAsync(
                account.Id, FirstHash, ConsumedAt, timeout.Token);
            Assert.That(firstConsumed, Is.True);

            // Act
            secondRequest = secondConsumer.TryConsumeAsync(
                account.Id, FirstHash, ConsumedAt.AddMinutes(1), timeout.Token);
            await transaction.CommitAsync(timeout.Token);
        }
        finally
        {
            secondConsumed = await secondRequest;
        }

        // Assert
        Assert.That(secondConsumed, Is.False);
        IBackupCodeStore reader = GetService<IBackupCodeStore>();
        BackupCodeLookupResult record = await reader.FindAsync(account.Id, FirstHash);
        Assert.That(record.Exists, Is.True);
        Assert.That(record.IsUsed, Is.True);
        Assert.That(record.IsRevoked, Is.False);
        Assert.That(record.UsedAt, Is.EqualTo(ConsumedAt));
    }

    [TestCase(0L)]
    [TestCase(1L)]
    [TestCase(9L)]
    [TestCase(3155378975999999999L)]
    public async Task TrySaveAsync_InfiniteOrSubMicrosecondTimestamp_ShouldRejectCode(
        long ticks)
    {
        UserAccount account = await CreateAccountAsync();
        IBackupCodeStore store = GetService<IBackupCodeStore>();
        DateTimeOffset invalidTimestamp = new(ticks, TimeSpan.Zero);

        bool saved = await store.TrySaveAsync(
            account.Id, FirstHash, invalidTimestamp);

        Assert.That(saved, Is.False);

        IBackupCodeStore reader = GetService<IBackupCodeStore>();
        BackupCodeLookupResult record =
            await reader.FindAsync(account.Id, FirstHash);
        Assert.That(record, Is.EqualTo(BackupCodeLookupResult.NotFound()));
    }

    [TestCase(0L)]
    [TestCase(1L)]
    [TestCase(9L)]
    [TestCase(3155378975999999999L)]
    public async Task TryConsumeAsync_InvalidTimestamp_ShouldPreserveCode(
        long ticks)
    {
        UserAccount account = await CreateAccountAsync();
        await SaveCodeAsync(account.Id, FirstHash);

        IBackupCodeConsumption consumer =
            GetService<IBackupCodeConsumption>();

        bool consumed = await consumer.TryConsumeAsync(
            account.Id, FirstHash, new DateTimeOffset(ticks, TimeSpan.Zero));

        Assert.That(consumed, Is.False);

        IBackupCodeStore reader = GetService<IBackupCodeStore>();
        BackupCodeLookupResult record =
            await reader.FindAsync(account.Id, FirstHash);

        Assert.That(record, Is.EqualTo(new BackupCodeLookupResult(
            true, false, CreatedAt, default, false, default)));
    }

    [TestCase(1L)]
    [TestCase(9L)]
    [TestCase(3155378975999999999L)]
    public async Task TryReplaceUnusedAsync_InvalidTimestamp_ShouldNotInsertCollection(
        long ticks)
    {
        UserAccount account = await CreateAccountAsync();
        DateTimeOffset invalidTimestamp = new(ticks, TimeSpan.Zero);

        Assert.That(BackupCodeRecord.TryCreate(
            account.Id, FirstHash, invalidTimestamp,
            out BackupCodeRecord record), Is.True);

        IBackupCodeStore store = GetService<IBackupCodeStore>();

        bool replaced = await store.TryReplaceUnusedAsync(
            account.Id, [record], invalidTimestamp);

        Assert.That(replaced, Is.False);

        IBackupCodeStore reader = GetService<IBackupCodeStore>();
        BackupCodeLookupResult persisted =
            await reader.FindAsync(account.Id, FirstHash);
        Assert.That(persisted, Is.EqualTo(BackupCodeLookupResult.NotFound()));
    }

    [TestCase(20, true)]
    [TestCase(21, false)]
    public async Task TryReplaceUnusedAsync_BatchLimit_ShouldPreserveAtomicity(
        int count, bool expected)
    {
        UserAccount account = await CreateAccountAsync();
        await SaveCodeAsync(account.Id, FirstHash);

        BackupCodeRecord[] records = Enumerable.Range(1, count)
            .Select(index => CreateRecord(
                account.Id,
                index.ToString("X64", System.Globalization.CultureInfo.InvariantCulture)))
            .ToArray();

        IBackupCodeStore store = GetService<IBackupCodeStore>();

        bool replaced = await store.TryReplaceUnusedAsync(
            account.Id, records, CreatedAt);

        Assert.That(replaced, Is.EqualTo(expected));

        IBackupCodeStore reader = GetService<IBackupCodeStore>();
        BackupCodeLookupResult oldRecord =
            await reader.FindAsync(account.Id, FirstHash);

        Assert.That(oldRecord, Is.EqualTo(new BackupCodeLookupResult(
            true, false, CreatedAt, default, expected,
            expected ? CreatedAt : default)));

        foreach (BackupCodeRecord record in records)
        {
            BackupCodeLookupResult persisted =
                await reader.FindAsync(account.Id, record.CodeHash);

            BackupCodeLookupResult expectedRecord = expected
                ? new BackupCodeLookupResult(
                    true, false, CreatedAt, default, false, default)
                : BackupCodeLookupResult.NotFound();

            Assert.That(persisted, Is.EqualTo(expectedRecord));
        }
    }

    [Test]
    public async Task TrySaveAndReplaceAsync_ExistingTransaction_ShouldRejectWrites()
    {
        UserAccount account = await CreateAccountAsync();
        await SaveCodeAsync(account.Id, FirstHash);

        await using AsyncServiceScope scope =
            Factory.Services.CreateAsyncScope();

        PlatformIdentityDbContext db = scope.ServiceProvider
            .GetRequiredService<PlatformIdentityDbContext>();
        IBackupCodeStore store = scope.ServiceProvider
            .GetRequiredService<IBackupCodeStore>();

        await using (IDbContextTransaction transaction =
            await db.Database.BeginTransactionAsync())
        {
            Assert.That(await store.TrySaveAsync(
                account.Id, SecondHash, CreatedAt), Is.False);

            Assert.That(await store.TryReplaceUnusedAsync(
                account.Id, [CreateRecord(account.Id, ThirdHash)],
                CreatedAt), Is.False);

            await transaction.CommitAsync();
        }

        IBackupCodeStore reader = GetService<IBackupCodeStore>();
        Assert.That(await reader.FindAsync(account.Id, FirstHash),
            Is.EqualTo(new BackupCodeLookupResult(
                true, false, CreatedAt, default, false, default)));
        Assert.That(await reader.FindAsync(account.Id, SecondHash),
            Is.EqualTo(BackupCodeLookupResult.NotFound()));
        Assert.That(await reader.FindAsync(account.Id, ThirdHash),
            Is.EqualTo(BackupCodeLookupResult.NotFound()));
    }

    [Test]
    public async Task TrySaveAndConsumeAsync_SubMicrosecondOffsetTime_ShouldNormalizeToUtc()
    {
        UserAccount account = await CreateAccountAsync();
        IBackupCodeStore store = GetService<IBackupCodeStore>();

        DateTimeOffset created =
            CreatedAt.AddTicks(19).ToOffset(TimeSpan.FromHours(2));
        DateTimeOffset consumed =
            CreatedAt.AddTicks(29).ToOffset(TimeSpan.FromHours(-5));

        Assert.That(await store.TrySaveAsync(
            account.Id, FirstHash, created), Is.True);

        IBackupCodeConsumption consumer =
            GetService<IBackupCodeConsumption>();

        Assert.That(await consumer.TryConsumeAsync(
            account.Id, FirstHash, consumed), Is.True);

        IBackupCodeStore reader = GetService<IBackupCodeStore>();
        BackupCodeLookupResult persisted =
            await reader.FindAsync(account.Id, FirstHash);

        Assert.That(persisted, Is.EqualTo(new BackupCodeLookupResult(
            true, true, CreatedAt.AddTicks(10),
            CreatedAt.AddTicks(20), false, default)));
        Assert.That(persisted.CreatedAt.Offset, Is.EqualTo(TimeSpan.Zero));
        Assert.That(persisted.UsedAt.Offset, Is.EqualTo(TimeSpan.Zero));
    }

    [Test]
    public async Task TryReplaceUnusedAsync_AlreadyUsedInput_ShouldPreserveExistingCollection()
    {
        UserAccount account = await CreateAccountAsync();
        await SaveCodeAsync(account.Id, FirstHash);

        BackupCodeRecord unused = CreateRecord(account.Id, SecondHash);
        BackupCodeRecord used = CreateRecord(account.Id, ThirdHash);

        Assert.That(used.TryMarkAsUsed(ConsumedAt), Is.True);

        IBackupCodeStore store = GetService<IBackupCodeStore>();

        bool replaced = await store.TryReplaceUnusedAsync(
            account.Id, [unused, used], CreatedAt);

        Assert.That(replaced, Is.False);

        IBackupCodeStore reader = GetService<IBackupCodeStore>();

        Assert.That(await reader.FindAsync(account.Id, FirstHash),
            Is.EqualTo(new BackupCodeLookupResult(
                true, false, CreatedAt, default, false, default)));
        Assert.That(await reader.FindAsync(account.Id, SecondHash),
            Is.EqualTo(BackupCodeLookupResult.NotFound()));
        Assert.That(await reader.FindAsync(account.Id, ThirdHash),
            Is.EqualTo(BackupCodeLookupResult.NotFound()));
    }
}
