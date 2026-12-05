using Platform.Api.Contracts.Identity;

namespace Platform.Identity.Tests.Controllers;

[TestFixture]
[Category("IDN-04")]
public sealed class PasswordRequestRedactionTests
{
    [Test]
    public void ToString_PasswordChangeRequest_ShouldRedactPasswords()
    {
        // Arrange
        const string currentPassword = "CurrentSecret123!";
        const string newPassword = "NewSecret456!";

        PasswordChangeRequest request =
            new(currentPassword, newPassword);

        // Act
        string output = request.ToString();

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(
                output,
                Is.EqualTo("PasswordChangeRequest { *** }"));

            Assert.That(
                output,
                Does.Not.Contain(currentPassword));

            Assert.That(
                output,
                Does.Not.Contain(newPassword));
        });
    }

    [Test]
    public void ToString_PasswordResetRequest_ShouldRedactEmail()
    {
        // Arrange
        const string email = "private@example.com";

        PasswordResetRequest request = new(email);

        // Act
        string output = request.ToString();

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(
                output,
                Is.EqualTo("PasswordResetRequest { *** }"));

            Assert.That(
                output,
                Does.Not.Contain(email));
        });
    }

    [Test]
    public void ToString_PasswordResetCompletionRequest_ShouldRedactSecrets()
    {
        // Arrange
        const string token = "secret-reset-token";
        const string password = "NewSecret456!";

        PasswordResetCompletionRequest request =
            new(token, password);

        // Act
        string output = request.ToString();

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(
                output,
                Is.EqualTo(
                    "PasswordResetCompletionRequest { *** }"));

            Assert.That(
                output,
                Does.Not.Contain(token));

            Assert.That(
                output,
                Does.Not.Contain(password));
        });
    }
}