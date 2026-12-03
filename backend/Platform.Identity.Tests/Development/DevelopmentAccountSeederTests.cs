using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.EntityFrameworkCore;
using Moq;
using Platform.Api.Development;
using Platform.Api.Models.Identity;
using Platform.Identity.Enums;
using Platform.Identity.Enums.Development;
using Platform.Identity.Interfaces;
using Platform.Identity.Interfaces.Credentials;
using Platform.Identity.Persistence;
using Platform.Identity.Services.Credentials;

namespace Platform.Identity.Tests.Development;

/// <summary>
/// OPS-01: the seed account definitions and the checks that refuse to seed before touching the database. Seeding
/// itself runs against PostgreSQL in <c>Integration/Development/DevelopmentAccountSeederIntegrationTests</c>.
/// </summary>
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
    public void IsDevelopmentEnvironment_OutsideDevelopment_ShouldReturnFalse(string environmentName)
    {
        // Arrange
        var environment = EnvironmentNamed(environmentName);

        // Act
        var isDevelopment = DevelopmentAccountSeeder.IsDevelopmentEnvironment(environment);

        // Assert
        Assert.That(isDevelopment, Is.False);
    }

    [Test]
    public void IsDevelopmentEnvironment_InDevelopment_ShouldReturnTrue()
    {
        // Arrange
        var environment = EnvironmentNamed(Environments.Development);

        // Act
        var isDevelopment = DevelopmentAccountSeeder.IsDevelopmentEnvironment(environment);

        // Assert
        Assert.That(isDevelopment, Is.True);
    }

    [TestCase("Production")]
    [TestCase("Staging")]
    public async Task SeedAsync_OutsideDevelopment_ShouldReturnNotDevelopment_BeforeTouchingTheDatabase(string environmentName)
    {
        // Arrange
        await using var context = ModelOnlyContext();
        var hasher = new Mock<IPasswordHasher>(MockBehavior.Strict);

        // Act
        var result = await DevelopmentAccountSeeder.SeedAsync(
            context, hasher.Object, "any-dev-password", EnvironmentNamed(environmentName));

        // Assert
        Assert.That(result.Outcome, Is.EqualTo(SeedOutcome.NotDevelopment));
        Assert.That(result.Added, Is.Zero);
        Assert.That(result.Updated, Is.Zero);
        Assert.That(result.PasswordsSet, Is.Zero);
        hasher.VerifyNoOtherCalls();
    }

    [Test]
    public async Task SeedAsync_BlankPassword_ShouldReturnInvalidPassword_BeforeTouchingTheDatabase()
    {
        // Arrange
        await using var context = ModelOnlyContext();
        var hasher = new Mock<IPasswordHasher>(MockBehavior.Strict);

        // Act
        var result = await DevelopmentAccountSeeder.SeedAsync(
            context, hasher.Object, "   ", EnvironmentNamed(Environments.Development));

        // Assert
        Assert.That(result.Outcome, Is.EqualTo(SeedOutcome.InvalidPassword));
        Assert.That(result.Added, Is.Zero);
        Assert.That(result.Updated, Is.Zero);
        Assert.That(result.PasswordsSet, Is.Zero);
        hasher.VerifyNoOtherCalls();
    }

    [Test]
    public async Task SeedAsync_NullPassword_ShouldReturnInvalidPassword_BeforeTouchingTheDatabase()
    {
        // Arrange
        await using var context = ModelOnlyContext();
        var hasher = new Mock<IPasswordHasher>(MockBehavior.Strict);

        // Act
        var result = await DevelopmentAccountSeeder.SeedAsync(
            context, hasher.Object, null, EnvironmentNamed(Environments.Development));

        // Assert
        Assert.That(result.Outcome, Is.EqualTo(SeedOutcome.InvalidPassword));
        Assert.That(result.Added, Is.Zero);
        Assert.That(result.Updated, Is.Zero);
        Assert.That(result.PasswordsSet, Is.Zero);
        hasher.VerifyNoOtherCalls();
    }

    [Test]
    public async Task SeedAsync_PasswordLongerThanLoginAllows_ShouldReturnInvalidPassword_BeforeTouchingTheDatabase()
    {
        // Arrange
        await using var context = ModelOnlyContext();
        var hasher = new Mock<IPasswordHasher>(MockBehavior.Strict);
        var password = new string('x', CredentialVerifier.MaxPasswordLength + 1);

        // Act
        var result = await DevelopmentAccountSeeder.SeedAsync(
            context, hasher.Object, password, EnvironmentNamed(Environments.Development));

        // Assert
        Assert.That(result.Outcome, Is.EqualTo(SeedOutcome.InvalidPassword));
        Assert.That(result.Added, Is.Zero);
        Assert.That(result.Updated, Is.Zero);
        Assert.That(result.PasswordsSet, Is.Zero);
        hasher.VerifyNoOtherCalls();
    }

    // IsDevelopment() is an extension method that reads only EnvironmentName.
    private static IHostEnvironment EnvironmentNamed(string name) =>
        Mock.Of<IHostEnvironment>(environment => environment.EnvironmentName == name);

    // Npgsql context for a database that is never reached: every test that uses it expects the seeder to refuse
    // before the first query. If the seeder opened a connection, the test would fail with a connection error.
    private static PlatformIdentityDbContext ModelOnlyContext() =>
        new(new DbContextOptionsBuilder<PlatformIdentityDbContext>()
            .UseNpgsql("Host=localhost;Database=model_only")
            .Options);
}
