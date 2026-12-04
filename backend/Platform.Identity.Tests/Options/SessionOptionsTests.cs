using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Moq;
using Platform.Identity.Options.Sessions;
using Platform.Identity.Composition;

namespace Platform.Identity.Tests.Options;

// US-14: session lifetime and inactivity timeouts, registered by AddIdentityModule. No database needed.
[TestFixture]
[Category("US-14")]
public sealed class SessionOptionsTests
{
    [Test]
    public void AddIdentityModule_WithoutSettings_UsesTheDefaultTimeouts()
    {
        // Arrange
        using var provider = Build(new Dictionary<string, string?>());

        // Act
        var options = provider.GetRequiredService<IOptions<SessionOptions>>().Value;

        // Assert
        Assert.That(options.AbsoluteLifetimeMinutes, Is.EqualTo(480));
        Assert.That(options.ActivityTimeoutMinutes, Is.EqualTo(45));
        Assert.That(options.MfaPendingTimeoutMinutes, Is.EqualTo(5));
    }

    [Test]
    public void AddIdentityModule_WithSessionSettings_UsesThem()
    {
        // Arrange
        using var provider = Build(Settings("600", "90", "10"));

        // Act
        var options = provider.GetRequiredService<IOptions<SessionOptions>>().Value;

        // Assert
        Assert.That(options.AbsoluteLifetimeMinutes, Is.EqualTo(600));
        Assert.That(options.ActivityTimeoutMinutes, Is.EqualTo(90));
        Assert.That(options.MfaPendingTimeoutMinutes, Is.EqualTo(10));
    }

    [TestCase("0", "45", "5", SessionOptionsValidator.NotPositive)]
    [TestCase("480", "45", "0", SessionOptionsValidator.NotPositive)]
    [TestCase("480", "45", "45", SessionOptionsValidator.MfaPendingNotShorter)]
    [TestCase("480", "481", "5", SessionOptionsValidator.ActivityExceedsLifetime)]
    public void AddIdentityModule_WithInvalidSessionSettings_FailsStartupValidation(
        string absoluteLifetime,
        string activityTimeout,
        string mfaPendingTimeout,
        string expectedFailure)
    {
        // Arrange
        using var provider = Build(Settings(absoluteLifetime, activityTimeout, mfaPendingTimeout));

        // Act
        var validate = () => provider.GetRequiredService<IStartupValidator>().Validate();

        // Assert
        Assert.That(validate, Throws.TypeOf<OptionsValidationException>()
            .With.Property(nameof(OptionsValidationException.Failures)).Contains(expectedFailure));
    }

    private static Dictionary<string, string?> Settings(
        string absoluteLifetime,
        string activityTimeout,
        string mfaPendingTimeout) => new()
    {
        [$"{SessionOptions.Section}:{nameof(SessionOptions.AbsoluteLifetimeMinutes)}"] = absoluteLifetime,
        [$"{SessionOptions.Section}:{nameof(SessionOptions.ActivityTimeoutMinutes)}"] = activityTimeout,
        [$"{SessionOptions.Section}:{nameof(SessionOptions.MfaPendingTimeoutMinutes)}"] = mfaPendingTimeout
    };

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
