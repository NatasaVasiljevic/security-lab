using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Platform.Identity.Composition;
using Platform.Identity.Development;
using Platform.Identity.Enums.Development;
using Platform.Identity.Persistence;
using Platform.Identity.Services;
using Platform.Identity.Services.Credentials;
using Platform.Identity.Tests.Helpers;

namespace Platform.Identity.Tests.Development;

/// <summary>
/// OPS-01: verifies the startup seeding entry point skips outside Development without connecting to an unreachable database,
/// and logs an invalid-password warning instead of reporting success.
/// </summary>
[TestFixture]
[Category("OPS-01")]
public sealed class SeedDevelopmentAccountsTests
{
    private const string DatabasePassword = "test-only-password";
    private const string UnreachableDatabase =
        $"Host=127.0.0.1;Port=1;Timeout=1;Database=model_only;Username=test;Password={DatabasePassword}";

    private CustomWebApplicationFactory<Program> _factory = null!;
    private Mock<ILogger> _logger = null!;

    [OneTimeSetUp]
    public void CreateFactory() => _factory = new CustomWebApplicationFactory<Program>();

    [OneTimeTearDown]
    public void DisposeFactory() => _factory.Dispose();

    [SetUp]
    public void CreateLogger()
    {
        _logger = new Mock<ILogger>();
        _logger.Setup(logger => logger.IsEnabled(It.IsAny<LogLevel>())).Returns(true);
    }

    [TestCase("Production")]
    [TestCase("Staging")]
    public async Task SeedDevelopmentAccounts_OutsideDevelopment_ShouldReturn_WithoutTouchingTheDatabase(
        string environmentName)
    {
        // Arrange
        using var host = Host(environmentName, UnreachableDatabase, "valid-test-password");
        var services = StartedServices(host);

        // Act
        await services.SeedDevelopmentAccountsAsync();

        // Assert
        VerifyLogged(
            LogLevel.Information, "Development accounts are skipped outside Development.", Times.Once());
        VerifyLogged(LogLevel.Warning, "Development accounts", Times.Never());
    }

    [Test]
    public async Task SeedDevelopmentAccounts_PasswordLongerThanLoginAllows_ShouldLogWarningWithOutcome_AndNotReportSuccess()
    {
        // Arrange
        var password = new string('p', CredentialVerifier.MaxPasswordLength + 1);
        using var host = Host(Environments.Development, UnreachableDatabase, password);
        var services = StartedServices(host);

        // Act
        await services.SeedDevelopmentAccountsAsync();

        // Assert
        VerifyLogged(LogLevel.Warning, nameof(SeedOutcome.InvalidPassword), Times.Once());
        VerifyLogged(LogLevel.Warning, DevelopmentAccountSeeder.PasswordConfigKey, Times.Once());
        VerifyLogged(level: null, password, Times.Never());
        VerifyLogged(LogLevel.Information, "added", Times.Never());
    }

    private WebApplicationFactory<Program> Host(
        string environmentName,
        string? connectionString,
        string? developmentPassword)
    {
        var logs = new Mock<ILoggerProvider>();
        logs.Setup(provider => provider.CreateLogger(It.IsAny<string>())).Returns(NullLogger.Instance);
        logs.Setup(provider => provider.CreateLogger(nameof(DevelopmentAccountSeeder))).Returns(_logger.Object);

        return _factory.WithWebHostBuilder(builder => builder
            .UseEnvironment(environmentName)
            .ConfigureAppConfiguration(configuration => configuration.AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    [$"ConnectionStrings:{IdentityModule.ConnectionStringName}"] = connectionString,
                    [DevelopmentAccountSeeder.PasswordConfigKey] = developmentPassword
                }))
            .ConfigureLogging(logging => logging.AddProvider(logs.Object))
            .ConfigureTestServices(services =>
                services.AddDbContext<PlatformIdentityDbContext>(options => options.UseNpgsql(connectionString))));
    }

    private IServiceProvider StartedServices(WebApplicationFactory<Program> host)
    {
        var services = host.Services;
        _logger.Invocations.Clear();
        return services;
    }

    private void VerifyLogged(LogLevel? level, string text, Times times) =>
        _logger.Verify(logger => logger.Log(
            It.Is<LogLevel>(logged => level == null || logged == level),
            It.IsAny<EventId>(),
            It.Is<It.IsAnyType>((state, _) => state != null && state.ToString()!.Contains(text)),
            It.IsAny<Exception?>(),
            It.IsAny<Func<It.IsAnyType, Exception?, string>>()), times);
}
