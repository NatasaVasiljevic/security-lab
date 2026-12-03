using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Moq;
using Platform.Identity.Options.Mfa;

namespace Platform.Identity.Tests.Options;

[TestFixture]
[Category("US-19")]
public sealed class MfaPolicyOptionsTests
{
    [Test]
    public void Validate_KnownRoles_Succeeds()
    {
        // Arrange
        var options = OptionsFor("Administrator", "Teacher");

        // Act
        var result = ValidatorFor("Production", "Administrator", "Teacher").Validate(null, options);

        // Assert
        Assert.That(result.Succeeded, Is.True);
    }

    [TestCase("teacher")]
    [TestCase("Teachr")]
    public void Validate_UnknownOrMiscasedRole_Fails(string role)
    {
        // Arrange
        var options = OptionsFor(role);

        // Act
        ValidateOptionsResult result = ValidatorFor("Production", role).Validate(null, options);

        // Assert
        Assert.That(result.Failed, Is.True);
        Assert.That(result.FailureMessage, Does.Contain(role));
    }

    [TestCase("")]
    [TestCase(" ")]
    public void Validate_ProductionWithBlankConfiguredRole_Fails(string role)
    {
        // Arrange
        var values = new Dictionary<string, string?>
        {
            [$"{MfaPolicyOptions.Section}:RequiredForRoles:0"] = role
        };
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var hostEnvironment = new Mock<IHostEnvironment>();
        hostEnvironment.SetupGet(value => value.EnvironmentName).Returns("Production");
        var options = new MfaPolicyOptions();
        configuration.GetSection(MfaPolicyOptions.Section).Bind(options);
        var validator = new MfaPolicyOptionsValidator(hostEnvironment.Object, configuration);

        // Act
        var result = validator.Validate(null, options);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(options.RequiredForRoles, Is.EqualTo(new[] { role }));
            Assert.That(result.Failed, Is.True);
            Assert.That(result.FailureMessage, Does.Contain("nepoznatu ulogu"));
        });
    }

    [Test]
    public void Validate_ProductionWithoutRoleList_Fails()
    {
        // Arrange
        var validator = ValidatorFor("Production");
        var options = new MfaPolicyOptions();

        // Act
        var result = validator.Validate(null, options);

        // Assert
        Assert.That(result.Failed, Is.True);
        Assert.That(result.FailureMessage, Does.Contain(MfaPolicyOptions.Section));
    }

    [Test]
    public void Validate_ProductionWithExplicitlyEmptyRoleList_Succeeds()
    {
        // Arrange
        var values = new Dictionary<string, string?>
        {
            [$"{MfaPolicyOptions.Section}:RequiredForRoles"] = ""
        };
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var hostEnvironment = new Mock<IHostEnvironment>();
        hostEnvironment.SetupGet(value => value.EnvironmentName).Returns("Production");
        var options = new MfaPolicyOptions();
        configuration.GetSection(MfaPolicyOptions.Section).Bind(options);
        var validator = new MfaPolicyOptionsValidator(hostEnvironment.Object, configuration);

        // Act
        var result = validator.Validate(null, options);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(options.RequiredForRoles, Is.Empty);
            Assert.That(result.Succeeded, Is.True);
        });
    }

    [Test]
    public void Validate_ProductionWithEmptyJsonArray_Succeeds()
    {
        // Arrange
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(
            """{"Identity":{"Mfa":{"RequiredForRoles":[]}}}"""));
        var configuration = new ConfigurationBuilder().AddJsonStream(stream).Build();
        var hostEnvironment = new Mock<IHostEnvironment>();
        hostEnvironment.SetupGet(value => value.EnvironmentName).Returns("Production");
        var validator = new MfaPolicyOptionsValidator(hostEnvironment.Object, configuration);

        // Act
        var result = validator.Validate(null, new MfaPolicyOptions());

        // Assert
        Assert.That(result.Succeeded, Is.True);
    }

    [Test]
    public void Validate_DevelopmentWithoutRoleList_Succeeds()
    {
        // Arrange
        var validator = ValidatorFor("Development");
        var options = new MfaPolicyOptions();

        // Act
        var result = validator.Validate(null, options);

        // Assert
        Assert.That(result.Succeeded, Is.True);
    }

    private static MfaPolicyOptions OptionsFor(params string[] roles) => new() { RequiredForRoles = [.. roles] };

    private static MfaPolicyOptionsValidator ValidatorFor(string environment, params string[] roles)
    {
        var values = new Dictionary<string, string?>();
        for (var index = 0; index < roles.Length; index++)
            values[$"{MfaPolicyOptions.Section}:RequiredForRoles:{index}"] = roles[index];

        var hostEnvironment = new Mock<IHostEnvironment>();
        hostEnvironment.SetupGet(value => value.EnvironmentName).Returns(environment);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        return new MfaPolicyOptionsValidator(hostEnvironment.Object, configuration);
    }
}
