using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Moq;
using Platform.Identity.Development;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Enums.Development;
using Platform.Identity.Interfaces;
using Platform.Identity.Interfaces.Credentials;
using Platform.Identity.Models.Development;
using Platform.Identity.Persistence;
using Platform.Identity.Tests.Helpers;

namespace Platform.Identity.Tests.Integration.Development;

/// <summary>
/// OPS-01: <see cref="DevelopmentAccountSeeder.SeedAsync"/> against the migrated identity schema in the shared
/// PostgreSQL. The checks that refuse to seed before touching the database are unit tests in
/// <c>Development/DevelopmentAccountSeederTests</c>.
/// </summary>
[TestFixture]
[NonParallelizable]
[Category("OPS-01")]
public sealed class DevelopmentAccountSeederIntegrationTests : IntegrationTestBase
{
    private const string SeedPassword = "seed-password-for-test";

    [Test]
    public async Task SeedAsync_EmptyDatabase_ShouldAddAllFourAccounts_WithExpectedRoleAndStatus()
    {
        // Arrange
        var hasher = TestHasher();

        // Act
        var result = await SeedAsync(hasher, SeedPassword);

        // Assert
        Assert.That(result.Outcome, Is.EqualTo(SeedOutcome.Seeded));
        Assert.That(result.Added, Is.EqualTo(4));
        Assert.That(result.Updated, Is.Zero);
        foreach (var expected in DevelopmentAccountSeeder.All)
        {
            var actual = await GetAsync<UserAccount>(expected.Id);
            Assert.That(actual, Is.Not.Null, expected.Email);
            Assert.That(actual!.Email, Is.EqualTo(expected.Email));
            Assert.That(actual.Role, Is.EqualTo(expected.Role));
            Assert.That(actual.Status, Is.EqualTo(expected.Status));
        }
    }

    [Test]
    public async Task SeedAsync_PendingMigration_ShouldReturnMigrationsPending_AndAddNothing()
    {
        // Arrange
        var context = GetService<PlatformIdentityDbContext>();
        var hasher = new Mock<IPasswordHasher>(MockBehavior.Strict);
        // The migration counts as pending only inside this transaction, which is never committed.
        await using var transaction = await context.Database.BeginTransactionAsync();
        await MigrationHistoryTestData.RemoveLatestAppliedMigrationRecordAsync(context);

        // Act
        var result = await DevelopmentAccountSeeder.SeedAsync(
            context, hasher.Object, SeedPassword, DevelopmentEnvironment());

        // Assert
        Assert.That(result, Is.EqualTo(SeedResult.Failed(SeedOutcome.MigrationsPending)));
        Assert.That(await context.Accounts.AnyAsync(), Is.False);
        hasher.VerifyNoOtherCalls();
    }

    [Test]
    public async Task SeedAsync_SecondRun_ShouldAddNothing_AndKeepTheHashes()
    {
        // Arrange
        var first = await SeedAsync(TestHasher(), SeedPassword);
        var hashes = await SeedAccountHashesAsync();

        // Act
        var second = await SeedAsync(TestHasher(), SeedPassword);

        // Assert
        Assert.That(first.Added, Is.EqualTo(4));
        Assert.That(second.Added, Is.Zero);
        Assert.That(second.Updated, Is.Zero);
        Assert.That(second.PasswordsSet, Is.Zero);
        Assert.That(await SeedAccountHashesAsync(), Is.EqualTo(hashes));
    }

    [Test]
    public async Task SeedAsync_ChangedPassword_ShouldReplaceTheHashesOfSeedAccounts()
    {
        // Arrange
        await SeedAsync(TestHasher(), SeedPassword);

        // Act
        var result = await SeedAsync(TestHasher(), "changed-seed-password");

        // Assert
        Assert.That(result.Added, Is.Zero);
        Assert.That(result.PasswordsSet, Is.EqualTo(4));
        Assert.That(
            (await SeedAccountHashesAsync()).Values,
            Has.All.EqualTo("test-hash:changed-seed-password"));
    }

    [Test]
    public async Task SeedAsync_ApplicationHasher_ShouldStoreOnlyAHash_NotThePassword()
    {
        // Arrange
        var hasher = GetService<IPasswordHasher>();

        // Act
        await SeedAsync(hasher, SeedPassword);

        // Assert
        var hashes = await SeedAccountHashesAsync();
        Assert.That(hashes.Values, Has.All.Matches<string?>(hash =>
            hash is not null && hash != SeedPassword && hasher.Verify(SeedPassword, hash)));
    }

    [Test]
    public async Task SeedAsync_SeedAccountsWithChangedStatusAndRole_ShouldRestoreThem_AndKeepTheHashes()
    {
        // Arrange
        await SeedAsync(TestHasher(), SeedPassword);
        var blocked = DevelopmentAccountSeeder.All.Single(account => account.Status == AccountStatus.Blocked);
        var teacher = DevelopmentAccountSeeder.All.Single(account => account.Role == AccountRole.Teacher);
        await UserTestData.SetStatusAndRoleAsync(Factory, blocked.Id, AccountStatus.Active, blocked.Role);
        await UserTestData.SetStatusAndRoleAsync(Factory, teacher.Id, teacher.Status, AccountRole.Student);
        var hashes = await SeedAccountHashesAsync();

        // Act
        var result = await SeedAsync(TestHasher(), SeedPassword);

        // Assert
        Assert.That(result.Added, Is.Zero);
        Assert.That(result.Updated, Is.EqualTo(2));
        Assert.That((await GetAsync<UserAccount>(blocked.Id))!.Status, Is.EqualTo(AccountStatus.Blocked));
        Assert.That((await GetAsync<UserAccount>(teacher.Id))!.Role, Is.EqualTo(AccountRole.Teacher));
        Assert.That(await SeedAccountHashesAsync(), Is.EqualTo(hashes));
    }

    [Test]
    public async Task SeedAsync_ExistingNonSeedAccount_ShouldLeaveItUnchanged()
    {
        // Arrange
        var other = await UserTestData.AddAsync(
            Factory, "other@example.com", "other-password", AccountStatus.Archived, AccountRole.Teacher);

        // Act
        var result = await SeedAsync(TestHasher(), SeedPassword);

        // Assert
        Assert.That(result.Added, Is.EqualTo(4));
        Assert.That(result.Updated, Is.Zero);
        var saved = await GetAsync<UserAccount>(other.Id);
        Assert.That(saved, Is.Not.Null);
        Assert.That(saved!.Status, Is.EqualTo(AccountStatus.Archived));
        Assert.That(saved.Role, Is.EqualTo(AccountRole.Teacher));
        Assert.That(saved.PasswordHash, Is.EqualTo(other.PasswordHash));
    }

    // Every run gets its own context, as every API start does.
    private static Task<SeedResult> SeedAsync(IPasswordHasher hasher, string password) =>
        DevelopmentAccountSeeder.SeedAsync(
            GetService<PlatformIdentityDbContext>(), hasher, password, DevelopmentEnvironment());

    private static async Task<Dictionary<string, string?>> SeedAccountHashesAsync()
    {
        var hashes = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var definition in DevelopmentAccountSeeder.All)
        {
            var account = await GetAsync<UserAccount>(definition.Id)
                ?? throw new InvalidOperationException($"Seed account {definition.Email} is missing.");
            hashes.Add(definition.Email, account.PasswordHash);
        }

        return hashes;
    }

    // IsDevelopment() is an extension method that reads only EnvironmentName.
    private static IHostEnvironment DevelopmentEnvironment() =>
        Mock.Of<IHostEnvironment>(environment => environment.EnvironmentName == Environments.Development);

    // A readable, deterministic hash, so the tests can tell which password a stored hash belongs to.
    private static IPasswordHasher TestHasher()
    {
        var hasher = new Mock<IPasswordHasher>();
        hasher.Setup(h => h.Hash(It.IsAny<string>()))
            .Returns((string password) => $"test-hash:{password}");
        hasher.Setup(h => h.Verify(It.IsAny<string>(), It.IsAny<string?>()))
            .Returns((string password, string? passwordHash) => passwordHash == $"test-hash:{password}");
        return hasher.Object;
    }
}
