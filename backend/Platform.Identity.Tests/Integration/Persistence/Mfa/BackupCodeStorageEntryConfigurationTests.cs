using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using NUnit.Framework;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Mfa;
using Platform.Identity.Models.Mfa;
using Platform.Identity.Persistence;
using Platform.Identity.Tests.Helpers;

namespace Platform.Identity.Tests.Integration.Persistence.Mfa;

[TestFixture]
[NonParallelizable]
[Category("IDN-09")]
public sealed class BackupCodeStorageEntryConfigurationTests : IntegrationTestBase
{
    private static readonly DateTimeOffset CreatedAt =
        new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset ChangedAt = CreatedAt.AddMinutes(1);
    private static readonly string ValidHash = new('A', 64);

    private static Task<UserAccount> CreateAccountAsync(string email = "backup-schema@example.com") =>
        UserTestData.AddAsync(Factory, email, "BackupTest123!", AccountStatus.Active);

    private static async Task InsertAsync(
        Guid id,
        Guid userId,
        string codeHash,
        DateTimeOffset createdAt,
        bool isUsed = false,
        DateTimeOffset usedAt = default,
        bool isRevoked = false,
        DateTimeOffset revokedAt = default)
    {
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        PlatformIdentityDbContext db = scope.ServiceProvider
            .GetRequiredService<PlatformIdentityDbContext>();

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO identity.backup_codes
                (id, user_id, code_hash, created_at, is_used, used_at, is_revoked, revoked_at)
            VALUES
                ({id}, {userId}, {codeHash}, {createdAt}, {isUsed}, {usedAt}, {isRevoked}, {revokedAt})
            """);
    }

    private static async Task AssertDatabaseViolationAsync(
        string sqlState,
        string constraintName,
        Func<Task> operation)
    {
        try
        {
            await operation();
        }
        catch (PostgresException exception)
        {
            Assert.That(exception.SqlState, Is.EqualTo(sqlState));
            Assert.That(exception.ConstraintName, Is.EqualTo(constraintName));
            return;
        }

        Assert.Fail("Expected PostgreSQL to reject the invalid backup code record.");
    }

    [TestCase("")]
    [TestCase("short")]
    [TestCase("a")]
    [TestCase("G")]
    [TestCase(" ")]
    [TestCase("\uFF21")]
    public async Task Insert_InvalidHash_ShouldRejectRecord(string invalidHash)
    {
        UserAccount account = await CreateAccountAsync();
        string hash = invalidHash.Length == 1
            ? invalidHash + ValidHash[1..]
            : invalidHash;

        await AssertDatabaseViolationAsync(
            PostgresErrorCodes.CheckViolation,
            "ck_backup_codes_hash_format",
            () => InsertAsync(Guid.NewGuid(), account.Id, hash, CreatedAt));
    }

    [Test]
    public async Task Insert_EmptyRecordId_ShouldRejectRecord()
    {
        UserAccount account = await CreateAccountAsync();

        await AssertDatabaseViolationAsync(
            PostgresErrorCodes.CheckViolation,
            "ck_backup_codes_valid_ids",
            () => InsertAsync(Guid.Empty, account.Id, ValidHash, CreatedAt));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task Insert_InfiniteCreationTime_ShouldRejectRecord(bool positiveInfinity)
    {
        UserAccount account = await CreateAccountAsync();
        DateTimeOffset invalidTime = positiveInfinity ? DateTimeOffset.MaxValue : default;

        await AssertDatabaseViolationAsync(
            PostgresErrorCodes.CheckViolation,
            "ck_backup_codes_created_at",
            () => InsertAsync(Guid.NewGuid(), account.Id, ValidHash, invalidTime));
    }

    [TestCase(false, 1)]
    [TestCase(true, 0)]
    [TestCase(true, -1)]
    [TestCase(true, 2)]
    public async Task Insert_InconsistentUsageState_ShouldRejectRecord(bool isUsed, int timestampKind)
    {
        UserAccount account = await CreateAccountAsync();
        DateTimeOffset usedAt = Timestamp(timestampKind);

        await AssertDatabaseViolationAsync(
            PostgresErrorCodes.CheckViolation,
            "ck_backup_codes_usage_state",
            () => InsertAsync(Guid.NewGuid(), account.Id, ValidHash, CreatedAt, isUsed, usedAt));
    }

    [TestCase(false, 1)]
    [TestCase(true, 0)]
    [TestCase(true, -1)]
    [TestCase(true, 2)]
    public async Task Insert_InconsistentRevocationState_ShouldRejectRecord(bool isRevoked, int timestampKind)
    {
        UserAccount account = await CreateAccountAsync();
        DateTimeOffset revokedAt = Timestamp(timestampKind);

        await AssertDatabaseViolationAsync(
            PostgresErrorCodes.CheckViolation,
            "ck_backup_codes_revocation_state",
            () => InsertAsync(Guid.NewGuid(), account.Id, ValidHash, CreatedAt,
                isRevoked: isRevoked, revokedAt: revokedAt));
    }

    [Test]
    public async Task Insert_UsedAndRevoked_ShouldRejectRecord()
    {
        UserAccount account = await CreateAccountAsync();

        await AssertDatabaseViolationAsync(
            PostgresErrorCodes.CheckViolation,
            "ck_backup_codes_exclusive_state",
            () => InsertAsync(Guid.NewGuid(), account.Id, ValidHash, CreatedAt,
                true, ChangedAt, true, ChangedAt));
    }

    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(false, true)]
    public async Task Insert_ValidState_ShouldPersistRecord(bool isUsed, bool isRevoked)
    {
        UserAccount account = await CreateAccountAsync();
        DateTimeOffset usedAt = isUsed ? CreatedAt : default;
        DateTimeOffset revokedAt = isRevoked ? CreatedAt : default;

        await InsertAsync(Guid.NewGuid(), account.Id, ValidHash, CreatedAt,
            isUsed, usedAt, isRevoked, revokedAt);

        IBackupCodeStore store = GetService<IBackupCodeStore>();
        BackupCodeLookupResult result = await store.FindAsync(account.Id, ValidHash);

        Assert.That(result, Is.EqualTo(new BackupCodeLookupResult(
            true, isUsed, CreatedAt, usedAt, isRevoked, revokedAt)));
    }

    [Test]
    public async Task Insert_DuplicateAccountHash_ShouldRejectRecord()
    {
        UserAccount account = await CreateAccountAsync();
        await InsertAsync(Guid.NewGuid(), account.Id, ValidHash, CreatedAt);

        await AssertDatabaseViolationAsync(
            PostgresErrorCodes.UniqueViolation,
            "ix_backup_codes_user_id_code_hash",
            () => InsertAsync(Guid.NewGuid(), account.Id, ValidHash, CreatedAt));
    }

    [Test]
    public async Task Insert_UnknownAccount_ShouldRejectRecord()
    {
        await AssertDatabaseViolationAsync(
            PostgresErrorCodes.ForeignKeyViolation,
            "FK_backup_codes_accounts_user_id",
            () => InsertAsync(Guid.NewGuid(), Guid.NewGuid(), ValidHash, CreatedAt));
    }

    [Test]
    public async Task Insert_SameHashForDifferentAccounts_ShouldPersistBothRecords()
    {
        UserAccount first = await CreateAccountAsync("backup-schema-first@example.com");
        UserAccount second = await CreateAccountAsync("backup-schema-second@example.com");

        await InsertAsync(Guid.NewGuid(), first.Id, ValidHash, CreatedAt);
        await InsertAsync(Guid.NewGuid(), second.Id, ValidHash, CreatedAt);

        IBackupCodeStore store = GetService<IBackupCodeStore>();
        Assert.That((await store.FindAsync(first.Id, ValidHash)).Exists, Is.True);
        Assert.That((await store.FindAsync(second.Id, ValidHash)).Exists, Is.True);
    }

    private static DateTimeOffset Timestamp(int kind) => kind switch
    {
        -1 => CreatedAt.AddMinutes(-1),
        1 => ChangedAt,
        2 => DateTimeOffset.MaxValue,
        _ => default
    };
}
