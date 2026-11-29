using Platform.Api.Contracts.Identity;

namespace Platform.Identity.Tests.Contracts.Mfa;

/// <summary>
/// IDN-06 (#252): MVC logs action arguments with <c>ToString()</c> at Trace level, so the step-up request must not
/// print the password (AUD-03, SEC-02).
/// </summary>
[TestFixture]
[Category("IDN-06")]
public sealed class MfaEnrollRequestTests
{
    [Test]
    public void ToString_WithPassword_ShouldNotContainPassword()
    {
        // Arrange
        const string password = "Current-Password-1!";
        var request = new MfaEnrollRequest(password);

        // Act
        var text = request.ToString();

        // Assert
        Assert.That(text, Does.Not.Contain(password));
    }
}
