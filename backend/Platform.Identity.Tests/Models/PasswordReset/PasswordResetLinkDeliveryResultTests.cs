using Platform.Identity.Enums.PasswordReset;
using Platform.Identity.Models.PasswordReset;

namespace Platform.Identity.Tests.Models.PasswordReset;

[TestFixture]
[Category("IDN-04")]
public sealed class PasswordResetLinkDeliveryResultTests
{
    [Test]
    public void IsSuccessful_DefaultOutcome_ShouldReturnFalse()
    {
        // Arrange
        PasswordResetLinkDeliveryResult result = new(default);

        // Act
        bool isSuccessful = result.IsSuccessful;

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(PasswordResetLinkDeliveryOutcome.Failed));

        Assert.That(isSuccessful, Is.False);
    }

    [TestCase(PasswordResetLinkDeliveryOutcome.Failed)]
    [TestCase(PasswordResetLinkDeliveryOutcome.InvalidRequest)]
    [TestCase(PasswordResetLinkDeliveryOutcome.InvalidConfiguration)]
    [TestCase(PasswordResetLinkDeliveryOutcome.RecipientUnavailable)]
    [TestCase(PasswordResetLinkDeliveryOutcome.TokenExpired)]
    [TestCase(PasswordResetLinkDeliveryOutcome.DeliveryFailed)]
    [TestCase(PasswordResetLinkDeliveryOutcome.TimedOut)]
    public void IsSuccessful_FailureOutcome_ShouldReturnFalse(
        PasswordResetLinkDeliveryOutcome outcome)
    {
        // Arrange
        PasswordResetLinkDeliveryResult result = new(outcome);

        // Act
        bool isSuccessful = result.IsSuccessful;

        // Assert
        Assert.That(isSuccessful, Is.False);
    }

    [TestCase(-1)]
    [TestCase(8)]
    [TestCase(int.MaxValue)]
    public void IsSuccessful_UndefinedOutcome_ShouldReturnFalse(
        int value)
    {
        // Arrange
        PasswordResetLinkDeliveryResult result =
            new((PasswordResetLinkDeliveryOutcome)value);

        // Act
        bool isSuccessful = result.IsSuccessful;

        // Assert
        Assert.That(isSuccessful, Is.False);
    }

    [Test]
    public void IsSuccessful_DeliveredOutcome_ShouldReturnTrue()
    {
        // Arrange
        PasswordResetLinkDeliveryResult result =
            PasswordResetLinkDeliveryResult.Delivered();

        // Act
        bool isSuccessful = result.IsSuccessful;

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(PasswordResetLinkDeliveryOutcome.Delivered));

        Assert.That(isSuccessful, Is.True);
    }

    [Test]
    public void Failed_WhenCreated_ShouldReturnFailedOutcome()
    {
        // Arrange & Act
        PasswordResetLinkDeliveryResult result =
            PasswordResetLinkDeliveryResult.Failed();

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(PasswordResetLinkDeliveryOutcome.Failed));

        Assert.That(result.IsSuccessful, Is.False);
    }

    [Test]
    public void InvalidRequest_WhenCreated_ShouldReturnInvalidRequestOutcome()
    {
        // Arrange & Act
        PasswordResetLinkDeliveryResult result =
            PasswordResetLinkDeliveryResult.InvalidRequest();

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(PasswordResetLinkDeliveryOutcome.InvalidRequest));

        Assert.That(result.IsSuccessful, Is.False);
    }

    [Test]
    public void InvalidConfiguration_WhenCreated_ShouldReturnInvalidConfigurationOutcome()
    {
        // Arrange & Act
        PasswordResetLinkDeliveryResult result =
            PasswordResetLinkDeliveryResult.InvalidConfiguration();

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                PasswordResetLinkDeliveryOutcome.InvalidConfiguration));

        Assert.That(result.IsSuccessful, Is.False);
    }

    [Test]
    public void RecipientUnavailable_WhenCreated_ShouldReturnRecipientUnavailableOutcome()
    {
        // Arrange & Act
        PasswordResetLinkDeliveryResult result =
            PasswordResetLinkDeliveryResult.RecipientUnavailable();

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                PasswordResetLinkDeliveryOutcome.RecipientUnavailable));

        Assert.That(result.IsSuccessful, Is.False);
    }

    [Test]
    public void TokenExpired_WhenCreated_ShouldReturnTokenExpiredOutcome()
    {
        // Arrange & Act
        PasswordResetLinkDeliveryResult result =
            PasswordResetLinkDeliveryResult.TokenExpired();

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(PasswordResetLinkDeliveryOutcome.TokenExpired));

        Assert.That(result.IsSuccessful, Is.False);
    }

    [Test]
    public void DeliveryFailed_WhenCreated_ShouldReturnDeliveryFailedOutcome()
    {
        // Arrange & Act
        PasswordResetLinkDeliveryResult result =
            PasswordResetLinkDeliveryResult.DeliveryFailed();

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(PasswordResetLinkDeliveryOutcome.DeliveryFailed));

        Assert.That(result.IsSuccessful, Is.False);
    }

    [Test]
    public void TimedOut_WhenCreated_ShouldReturnTimedOutOutcome()
    {
        // Arrange & Act
        PasswordResetLinkDeliveryResult result =
            PasswordResetLinkDeliveryResult.TimedOut();

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(PasswordResetLinkDeliveryOutcome.TimedOut));

        Assert.That(result.IsSuccessful, Is.False);
    }
}
