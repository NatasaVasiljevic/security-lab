using Microsoft.Extensions.Options;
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
        var result = new MfaPolicyOptionsValidator().Validate(null, options);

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
        ValidateOptionsResult result = new MfaPolicyOptionsValidator().Validate(null, options);

        // Assert
        Assert.That(result.Failed, Is.True);
        Assert.That(result.FailureMessage, Does.Contain(role));
    }

    private static MfaPolicyOptions OptionsFor(params string[] roles) => new() { RequiredForRoles = [.. roles] };
}
