using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.EntityFrameworkCore;
using Moq;
using Platform.Api.Development;
using Platform.Api.Models.Identity;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces;
using Platform.Identity.Persistence;
using Platform.Identity.Services;

namespace Platform.Identity.Tests.Development;

[TestFixture]
[Category("OPS-01")]
public sealed class DevelopmentAccountSeederTests
{
    [Test]
    public void All_SeedDefinitions_ShouldHaveStudentTeacherAdministratorAndBlockedAccount()
    {
        // Act
        var accounts = DevelopmentAccountSeeder.All;

        // Assert
        Assert.That(accounts, Has.Count.EqualTo(4));
        Assert.That(accounts.Count(account => account.Status == AccountStatus.Blocked), Is.EqualTo(1));
        Assert.That(
            accounts
                .Where(account => account.Status == AccountStatus.Active)
                .Select(account => account.Role),
            Is.EquivalentTo(new[] { AccountRole.Student, AccountRole.Teacher, AccountRole.Administrator }));
    }

    [Test]
    public void All_SeedDefinitions_ShouldHaveUniqueIdsAndEmails()
    {
        // Act
        var accounts = DevelopmentAccountSeeder.All;

        // Assert
        Assert.That(accounts.Select(account => account.Id).Distinct().Count(), Is.EqualTo(accounts.Count));
        Assert.That(
            accounts.Select(account => account.Email).Distinct(StringComparer.Ordinal).Count(),
            Is.EqualTo(accounts.Count));
    }

    [Test]
    public void All_SeedDefinitions_ShouldUseTheReservedExampleDomain()
    {
        // Act
        var emails = DevelopmentAccountSeeder.All.Select(account => account.Email);

        // Assert
        Assert.That(emails, Has.All.Matches<string>(email => email is not null && email.EndsWith("@example.com")));
    }

    [Test]
    public void All_SeedDefinitions_ShouldHaveEmailsInTheNormalizedFormUsedByLogin()
    {
        // Act
        var emails = DevelopmentAccountSeeder.All.Select(account => account.Email);

        // Assert
        Assert.That(
            emails,
            Has.All.Matches<string>(email => email is not null && email == CredentialVerifier.NormalizeEmail(email)));
    }

    [Test]
    public void All_AdministratorAccount_ShouldUseTheIdFromStubAdminIds()
    {
        // Arrange
        var settingsPath = Path.Combine(AppContext.BaseDirectory, "appsettings.Development.json");

        // Act
        var administrator = DevelopmentAccountSeeder.All.Single(account => account.Role == AccountRole.Administrator);

        // Assert
        Assert.That(administrator.Id, Is.EqualTo(DevelopmentAccountSeeder.AdminId));

        if (!File.Exists(settingsPath))
            Assert.Ignore("appsettings.Development.json is not available in the test output directory.");

        using var settings = JsonDocument.Parse(File.ReadAllText(settingsPath));
        var adminIds = settings.RootElement.GetProperty("Stub").GetProperty("AdminIds").GetString();
        Assert.That(adminIds, Does.Contain(DevelopmentAccountSeeder.AdminId.ToString()));
    }

    [TestCase("Production")]
    [TestCase("Staging")]
    public void RequireDevelopment_OutsideDevelopment_ShouldThrow(string environmentName)
    {
        // Arrange
        var environment = EnvironmentNamed(environmentName);

        // Act & Assert
        Assert.Throws<InvalidOperationException>(() => DevelopmentAccountSeeder.RequireDevelopment(environment));
    }

    [Test]
    public void RequireDevelopment_InDevelopment_ShouldNotThrow()
    {
        // Arrange
        var environment = EnvironmentNamed(Environments.Development);

        // Act & Assert
        Assert.DoesNotThrow(() => DevelopmentAccountSeeder.RequireDevelopment(environment));
    }

    [TestCase("Production")]
    [TestCase("Staging")]
    public async Task SeedAsync_OutsideDevelopment_ShouldThrow_BeforeTouchingTheDatabase(string environmentName)
    {
        // Arrange
        using var provider = BuildProvider();
        using var scope = provider.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<PlatformIdentityDbContext>();
        var hasher = new Mock<IPasswordHasher>(MockBehavior.Strict);

        // Act & Assert
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => DevelopmentAccountSeeder.SeedAsync(
                context, hasher.Object, "any-dev-password", EnvironmentNamed(environmentName)));
        hasher.VerifyNoOtherCalls();
    }

    [Test]
    public async Task SeedAsync_BlankPassword_ShouldThrow_BeforeTouchingTheDatabase()
    {
        // Arrange
        using var provider = BuildProvider();
        using var scope = provider.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<PlatformIdentityDbContext>();
        var hasher = new Mock<IPasswordHasher>(MockBehavior.Strict);

        // Act & Assert
        await Assert.ThrowsAsync<ArgumentException>(
            () => DevelopmentAccountSeeder.SeedAsync(
                context, hasher.Object, "   ", EnvironmentNamed(Environments.Development)));
        hasher.VerifyNoOtherCalls();
    }

    [Test]
    public async Task SeedAsync_PasswordLongerThanLoginAllows_ShouldThrow_BeforeTouchingTheDatabase()
    {
        // Arrange
        using var provider = BuildProvider();
        using var scope = provider.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<PlatformIdentityDbContext>();
        var hasher = new Mock<IPasswordHasher>(MockBehavior.Strict);
        var password = new string('x', CredentialVerifier.MaxPasswordLength + 1);

        // Act & Assert
        await Assert.ThrowsAsync<ArgumentException>(
            () => DevelopmentAccountSeeder.SeedAsync(
                context, hasher.Object, password, EnvironmentNamed(Environments.Development)));
        hasher.VerifyNoOtherCalls();
    }

    [Test]
    public async Task SeedAsync_EmptyDatabase_ShouldAddAllFourAccounts_WithExpectedRoleAndStatus()
    {
        // Arrange
        await using var context = InMemoryContext();

        // Act
        var result = await SeedAsync(context);

        // Assert
        Assert.That(result.Added, Is.EqualTo(4));
        Assert.That(result.Updated, Is.Zero);
        var accounts = await context.Accounts.AsNoTracking().ToListAsync();
        Assert.That(accounts, Has.Count.EqualTo(4));
        foreach (var expected in DevelopmentAccountSeeder.All)
        {
            var actual = accounts.Single(account => account.Email == expected.Email);
            Assert.That(actual.Id, Is.EqualTo(expected.Id));
            Assert.That(actual.Role, Is.EqualTo(expected.Role));
            Assert.That(actual.Status, Is.EqualTo(expected.Status));
        }
    }

    [Test]
    public async Task SeedAsync_SecondRun_ShouldAddNothing_AndKeepTheHashes()
    {
        // Arrange
        await using var context = InMemoryContext();
        var first = await SeedAsync(context);
        var hashes = await context.Accounts.AsNoTracking()
            .ToDictionaryAsync(account => account.Email, account => account.PasswordHash);

        // Act
        var second = await SeedAsync(context);

        // Assert
        Assert.That(first.Added, Is.EqualTo(4));
        Assert.That(second.Added, Is.Zero);
        Assert.That(second.Updated, Is.Zero);
        Assert.That(second.PasswordsSet, Is.Zero);
        Assert.That(
            await context.Accounts.AsNoTracking().ToDictionaryAsync(account => account.Email, account => account.PasswordHash),
            Is.EqualTo(hashes));
    }

    [Test]
    public async Task SeedAsync_ChangedPassword_ShouldReplaceTheHashesOfSeedAccounts()
    {
        // Arrange
        await using var context = InMemoryContext();
        await SeedAsync(context);

        // Act
        var result = await DevelopmentAccountSeeder.SeedWithoutMigrationCheckAsync(
            context, TestHasher(), "changed-seed-password", EnvironmentNamed(Environments.Development));

        // Assert
        Assert.That(result.Added, Is.Zero);
        Assert.That(result.PasswordsSet, Is.EqualTo(4));
        Assert.That(
            await context.Accounts.AsNoTracking().Select(account => account.PasswordHash).ToListAsync(),
            Has.All.EqualTo("test-hash:changed-seed-password"));
    }

    [Test]
    public async Task SeedAsync_BCryptHasher_ShouldStoreOnlyAHash_NotThePassword()
    {
        // Arrange
        await using var context = InMemoryContext();
        const string password = "seed-password-for-test";

        // Act
        await DevelopmentAccountSeeder.SeedWithoutMigrationCheckAsync(
            context, new BCryptPasswordHasher(), password, EnvironmentNamed(Environments.Development));

        // Assert
        var accounts = await context.Accounts.AsNoTracking().ToListAsync();
        Assert.That(accounts, Has.Count.EqualTo(4));
        Assert.That(accounts, Has.All.Matches<UserAccount>(account =>
            account?.PasswordHash is not null &&
            account.PasswordHash != password &&
            new BCryptPasswordHasher().Verify(password, account.PasswordHash)));
    }

    [Test]
    public async Task SeedAsync_SeedAccountsWithChangedStatusAndRole_ShouldRestoreThem_AndKeepTheHashes()
    {
        // Arrange
        await using var context = InMemoryContext();
        await SeedAsync(context);
        var blocked = await context.Accounts.SingleAsync(account => account.Email == "blocked@example.com");
        var teacher = await context.Accounts.SingleAsync(account => account.Email == "teacher@example.com");
        var hashes = new[] { blocked.PasswordHash, teacher.PasswordHash };
        blocked.Status = AccountStatus.Active;
        teacher.Role = AccountRole.Student;
        await context.SaveChangesAsync();

        // Act
        var result = await SeedAsync(context);

        // Assert
        Assert.That(result.Added, Is.Zero);
        Assert.That(result.Updated, Is.EqualTo(2));
        Assert.That(blocked.Status, Is.EqualTo(AccountStatus.Blocked));
        Assert.That(teacher.Role, Is.EqualTo(AccountRole.Teacher));
        Assert.That(new[] { blocked.PasswordHash, teacher.PasswordHash }, Is.EqualTo(hashes));
    }

    [Test]
    public async Task SeedAsync_ExistingNonSeedAccount_ShouldLeaveItUnchanged()
    {
        // Arrange
        await using var context = InMemoryContext();
        var other = new UserAccount(
            Guid.Parse("33333333-3333-3333-3333-333333333333"),
            "other@example.com",
            AccountStatus.Archived,
            AccountRole.Teacher);
        other.SetPasswordHash("existing-hash");
        context.Accounts.Add(other);
        await context.SaveChangesAsync();

        // Act
        var result = await SeedAsync(context);

        // Assert
        Assert.That(result.Added, Is.EqualTo(4));
        Assert.That(result.Updated, Is.Zero);
        var saved = await context.Accounts.AsNoTracking().SingleAsync(account => account.Id == other.Id);
        Assert.That(saved.Status, Is.EqualTo(AccountStatus.Archived));
        Assert.That(saved.Role, Is.EqualTo(AccountRole.Teacher));
        Assert.That(saved.PasswordHash, Is.EqualTo("existing-hash"));
    }

    private static Task<SeedResult> SeedAsync(PlatformIdentityDbContext context) =>
        DevelopmentAccountSeeder.SeedWithoutMigrationCheckAsync(
            context, TestHasher(), "seed-password-for-test", EnvironmentNamed(Environments.Development));

    private static PlatformIdentityDbContext InMemoryContext()
    {
        var options = new DbContextOptionsBuilder<PlatformIdentityDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        return new PlatformIdentityDbContext(options);
    }

    // IsDevelopment() is an extension method that reads only EnvironmentName.
    private static IHostEnvironment EnvironmentNamed(string name) =>
        Mock.Of<IHostEnvironment>(environment => environment.EnvironmentName == name);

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

    private static ServiceProvider BuildProvider()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [$"ConnectionStrings:{IdentityModule.ConnectionStringName}"] = "Host=localhost;Database=model_only"
            })
            .Build();

        return new ServiceCollection().AddIdentityModule(configuration).BuildServiceProvider();
    }
}
