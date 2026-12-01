using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.EntityFrameworkCore;
using Moq;
using Platform.Api.Development;
using Platform.Identity.Enums;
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
        await using var context = ModelOnlyContext();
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
        await using var context = ModelOnlyContext();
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
        await using var context = ModelOnlyContext();
        var hasher = new Mock<IPasswordHasher>(MockBehavior.Strict);
        var password = new string('x', CredentialVerifier.MaxPasswordLength + 1);

        // Act & Assert
        await Assert.ThrowsAsync<ArgumentException>(
            () => DevelopmentAccountSeeder.SeedAsync(
                context, hasher.Object, password, EnvironmentNamed(Environments.Development)));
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
