using Platform.Identity.Models.Credentials;

namespace Platform.Identity.Tests.Models.Credentials;

[TestFixture]
[Category("IDN-04")]
public sealed class PasswordChangeResultTests
{
    [TestCase(PasswordChangeOutcome.Success, true)]
    [TestCase(PasswordChangeOutcome.Failed, false)]
    [TestCase(PasswordChangeOutcome.NotAuthenticated, false)]
    [TestCase(PasswordChangeOutcome.InvalidCurrentPassword, false)]
    [TestCase(PasswordChangeOutcome.InvalidNewPassword, false)]
    public void IsSuccessful_KnownOutcome_ShouldReturnExpectedValue(
        PasswordChangeOutcome outcome,
        bool expected)
    {
        // Arrange
        PasswordChangeResult result =
            new(outcome);

        // Act
        bool successful =
            result.IsSuccessful;

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(
                successful,
                Is.EqualTo(expected));

            Assert.That(
                result.Outcome,
                Is.EqualTo(outcome));
        });
    }

    [Test]
    public void IsSuccessful_DefaultOutcome_ShouldReturnFalse()
    {
        // Arrange
        PasswordChangeOutcome outcome =
            default;

        PasswordChangeResult result =
            new(outcome);

        // Act
        bool successful =
            result.IsSuccessful;

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(
                outcome,
                Is.EqualTo(
                    PasswordChangeOutcome.Failed));

            Assert.That(
                successful,
                Is.False);
        });
    }

    [TestCase(-1)]
    [TestCase(5)]
    [TestCase(int.MaxValue)]
    [TestCase(int.MinValue)]
    public void IsSuccessful_UnknownOutcome_ShouldReturnFalse(
        int value)
    {
        // Arrange
        PasswordChangeResult result =
            new((PasswordChangeOutcome)value);

        // Act
        bool successful =
            result.IsSuccessful;

        // Assert
        Assert.That(
            successful,
            Is.False);
    }
}
