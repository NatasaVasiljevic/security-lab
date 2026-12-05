using Platform.Identity.Enums.PasswordReset;
using Platform.Identity.Interfaces.PasswordReset;
using Platform.Identity.Models.PasswordReset;
using Platform.Identity.Services.PasswordReset;

namespace Platform.Identity.Tests.Integration.Persistence.PasswordReset;

[TestFixture]
[NonParallelizable]
[Category("IDN-04")]
public sealed class PasswordResetLinkSenderRegistrationTests
    : IntegrationTestBase
{
    [Test]
    public void Resolve_LinkSenderRegistration_ShouldReturnExpectedImplementation()
    {
        // Arrange & Act
        IPasswordResetLinkSender sender =
            GetService<IPasswordResetLinkSender>();

        // Assert
        Assert.That(
            sender,
            Is.TypeOf<SmtpPasswordResetLinkSender>());
    }

    [Test]
    public void Resolve_MailTransportRegistration_ShouldReturnExpectedImplementation()
    {
        // Arrange & Act
        IPasswordResetMailTransport transport =
            GetService<IPasswordResetMailTransport>();

        // Assert
        Assert.That(
            transport,
            Is.TypeOf<SmtpPasswordResetMailTransport>());
    }

    [Test]
    public async Task SendAsync_ExpiredTokenThroughRegisteredSender_ShouldReturnTokenExpired()
    {
        // Arrange
        IPasswordResetLinkSender sender =
            GetService<IPasswordResetLinkSender>();

        IResetTokenGenerator generator =
            GetService<IResetTokenGenerator>();

        TimeProvider clock =
            GetService<TimeProvider>();

        string token = generator.GenerateToken();

        // Act
        PasswordResetLinkDeliveryResult result =
            await sender.SendAsync(
                Guid.NewGuid(),
                token,
                clock.GetUtcNow().AddMinutes(-1));

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                PasswordResetLinkDeliveryOutcome.TokenExpired));

        Assert.That(result.IsSuccessful, Is.False);
    }
}
