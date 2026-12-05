using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Platform.Identity.Options.Login;
using Moq;
using Platform.Identity.Composition;

namespace Platform.Identity.Tests.Options;

// IDN-05: lockout settings. No database needed.
[TestFixture]
[Category("IDN-05")]
public sealed class IdentityLockoutOptionsTests
{
    [Test]
    public void Bind_NoSettings_ShouldUseFiveAttemptsAndFifteenMinutes()
    {
        // Arrange
        using var provider = Build(new Dictionary<string, string?>());

        // Act
        var lockout = provider.GetRequiredService<IOptions<IdentityLockoutOptions>>().Value;

        // Assert
        Assert.That(lockout.MaxFailedAccessAttempts, Is.EqualTo(5));
        Assert.That(lockout.LockoutMinutes, Is.EqualTo(15));
    }

    [Test]
    public void Bind_ConfiguredValues_ShouldUseThem()
    {
        // Arrange
        using var provider = Build(new Dictionary<string, string?>
        {
            ["Identity:Lockout:MaxFailedAccessAttempts"] = "3",
            ["Identity:Lockout:LockoutMinutes"] = "30"
        });

        // Act
        var lockout = provider.GetRequiredService<IOptions<IdentityLockoutOptions>>().Value;

        // Assert
        Assert.That(lockout.MaxFailedAccessAttempts, Is.EqualTo(3));
        Assert.That(lockout.LockoutMinutes, Is.EqualTo(30));
    }

    [TestCase(0, 15, "MaxFailedAccessAttempts")]
    [TestCase(21, 15, "MaxFailedAccessAttempts")]
    [TestCase(5, 0, "LockoutMinutes")]
    [TestCase(5, 1441, "LockoutMinutes")]
    [TestCase(-1, -1, "MaxFailedAccessAttempts", "LockoutMinutes")]
    public void Validate_OutOfRangeValues_ShouldFail(int attempts, int minutes, params string[] expectedKeys)
    {
        // Arrange
        var validator = new IdentityLockoutOptionsValidator();
        var options = new IdentityLockoutOptions { MaxFailedAccessAttempts = attempts, LockoutMinutes = minutes };

        // Act
        var result = validator.Validate(string.Empty, options);

        // Assert
        Assert.That(result.Failed, Is.True);
        Assert.That(result.Failures, Has.Exactly(expectedKeys.Length).Items);
        foreach (var key in expectedKeys)
            Assert.That(result.Failures, Has.Some.Contains($"Identity:Lockout:{key}"));
    }

    [TestCase(1, 1)]
    [TestCase(20, 1440)]
    [TestCase(1, 1440)]
    [TestCase(20, 1)]
    public void Validate_BoundaryValues_ShouldSucceed(int attempts, int minutes)
    {
        // Arrange
        var validator = new IdentityLockoutOptionsValidator();
        var options = new IdentityLockoutOptions { MaxFailedAccessAttempts = attempts, LockoutMinutes = minutes };

        // Act
        var result = validator.Validate(string.Empty, options);

        // Assert
        Assert.That(result.Succeeded, Is.True);
    }

    // ValidateOnStart wiring, checked through the startup validator of the module's container. The start is
    // awaited without rethrowing, so only its completion status is checked.
    [Test]
    public async Task Startup_OutOfRangeSetting_ShouldFailValidation()
    {
        // Arrange
        using var provider = Build(new Dictionary<string, string?>
        {
            ["Identity:Lockout:MaxFailedAccessAttempts"] = "0"
        });
        var validator = provider.GetRequiredService<IStartupValidator>();

        // Act
        var start = Task.Run(validator.Validate);
        await start.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

        // Assert
        Assert.That(start.Status, Is.EqualTo(TaskStatus.Faulted));
    }

    // Control case for the test above: with default settings the same start completes, so the lockout setting
    // is what makes it fail.
    [Test]
    public async Task Startup_DefaultSettings_ShouldPassValidation()
    {
        // Arrange
        using var provider = Build(new Dictionary<string, string?>());
        var validator = provider.GetRequiredService<IStartupValidator>();

        // Act
        var start = Task.Run(validator.Validate);
        await start.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

        // Assert
        Assert.That(start.Status, Is.EqualTo(TaskStatus.RanToCompletion));
    }

    private static ServiceProvider Build(Dictionary<string, string?> settings)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        var environment = new Mock<IHostEnvironment>();
        environment.SetupGet(value => value.EnvironmentName).Returns(Environments.Development);
        services.AddSingleton(environment.Object);
        services.AddIdentityModule(configuration);
        return services.BuildServiceProvider();
    }
}
