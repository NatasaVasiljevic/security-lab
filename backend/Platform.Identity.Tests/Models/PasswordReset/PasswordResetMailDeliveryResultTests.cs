using Platform.Identity.Enums.PasswordReset;
using Platform.Identity.Models.PasswordReset;

namespace Platform.Identity.Tests.Models.PasswordReset;

[TestFixture]
[Category("IDN-04")]
public sealed class PasswordResetMailDeliveryResultTests
{
    [Test]
    public void IsSuccessful_DefaultOutcome_ShouldReturnFalse()
    {
        // Arrange
        PasswordResetMailDeliveryResult result =
            new(default);

        // Act
        bool isSuccessful = result.IsSuccessful;

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                PasswordResetMailDeliveryOutcome.Failed));

        Assert.That(isSuccessful, Is.False);
    }

    [TestCase(PasswordResetMailDeliveryOutcome.Failed)]
    [TestCase(PasswordResetMailDeliveryOutcome.InvalidConfiguration)]
    [TestCase(PasswordResetMailDeliveryOutcome.InvalidMessage)]
    [TestCase(PasswordResetMailDeliveryOutcome.TimedOut)]
    public void IsSuccessful_FailureOutcome_ShouldReturnFalse(
        PasswordResetMailDeliveryOutcome outcome)
    {
        // Arrange
        PasswordResetMailDeliveryResult result =
            new(outcome);

        // Act
        bool isSuccessful = result.IsSuccessful;

        // Assert
        Assert.That(isSuccessful, Is.False);
    }

    [TestCase(-1)]
    [TestCase(5)]
    [TestCase(int.MaxValue)]
    public void IsSuccessful_UndefinedOutcome_ShouldReturnFalse(
        int value)
    {
        // Arrange
        PasswordResetMailDeliveryResult result =
            new((PasswordResetMailDeliveryOutcome)value);

        // Act
        bool isSuccessful = result.IsSuccessful;

        // Assert
        Assert.That(isSuccessful, Is.False);
    }

    [Test]
    public void IsSuccessful_DeliveredOutcome_ShouldReturnTrue()
    {
        // Arrange
        PasswordResetMailDeliveryResult result =
            new(PasswordResetMailDeliveryOutcome.Delivered);

        // Act
        bool isSuccessful = result.IsSuccessful;

        // Assert
        Assert.That(isSuccessful, Is.True);
    }

    [Test]
    public void Failed_WhenCreated_ShouldReturnFailedOutcome()
    {
        // Arrange & Act
        PasswordResetMailDeliveryResult result =
            PasswordResetMailDeliveryResult.Failed();

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                PasswordResetMailDeliveryOutcome.Failed));

        Assert.That(result.IsSuccessful, Is.False);
    }

    [Test]
    public void InvalidConfiguration_WhenCreated_ShouldReturnInvalidConfigurationOutcome()
    {
        // Arrange & Act
        PasswordResetMailDeliveryResult result =
            PasswordResetMailDeliveryResult.InvalidConfiguration();

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                PasswordResetMailDeliveryOutcome.InvalidConfiguration));

        Assert.That(result.IsSuccessful, Is.False);
    }

    [Test]
    public void InvalidMessage_WhenCreated_ShouldReturnInvalidMessageOutcome()
    {
        // Arrange & Act
        PasswordResetMailDeliveryResult result =
            PasswordResetMailDeliveryResult.InvalidMessage();

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                PasswordResetMailDeliveryOutcome.InvalidMessage));

        Assert.That(result.IsSuccessful, Is.False);
    }

    [Test]
    public void TimedOut_WhenCreated_ShouldReturnTimedOutOutcome()
    {
        // Arrange & Act
        PasswordResetMailDeliveryResult result =
            PasswordResetMailDeliveryResult.TimedOut();

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                PasswordResetMailDeliveryOutcome.TimedOut));

        Assert.That(result.IsSuccessful, Is.False);
    }

    [Test]
    public void Delivered_WhenCreated_ShouldReturnDeliveredOutcome()
    {
        // Arrange & Act
        PasswordResetMailDeliveryResult result =
            PasswordResetMailDeliveryResult.Delivered();

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                PasswordResetMailDeliveryOutcome.Delivered));

        Assert.That(result.IsSuccessful, Is.True);
    }
}
