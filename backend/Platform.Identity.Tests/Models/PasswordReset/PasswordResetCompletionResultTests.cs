using Platform.Identity.Enums.PasswordReset;
using Platform.Identity.Models.PasswordReset;

namespace Platform.Identity.Tests.Models.PasswordReset;

[TestFixture]
[Category("IDN-04")]
public sealed class PasswordResetCompletionResultTests
{
    [Test]
    public void Success_CompletedOperation_ShouldReturnSuccessfulResult()
    {
        // Arrange & Act
        PasswordResetCompletionResult result =
            PasswordResetCompletionResult.Success();

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccessful, Is.True);

            Assert.That(
                result.Outcome,
                Is.EqualTo(
                    PasswordResetCompletionOutcome.Completed));

            Assert.That(
                result.Message,
                Is.EqualTo(
                    "Lozinka je uspesno resetovana."));

            Assert.That(result.PasswordErrors, Is.Empty);
        });
    }

    [Test]
    public void Rejected_InvalidToken_ShouldReturnUnsuccessfulResult()
    {
        // Arrange & Act
        PasswordResetCompletionResult result =
            PasswordResetCompletionResult.Rejected();

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccessful, Is.False);

            Assert.That(
                result.Outcome,
                Is.EqualTo(
                    PasswordResetCompletionOutcome.Rejected));

            Assert.That(
                result.Message,
                Is.EqualTo(
                    "Reset token nije validan ili vise ne vazi."));

            Assert.That(result.PasswordErrors, Is.Empty);
        });
    }

    [Test]
    public void Unavailable_InfrastructureFailure_ShouldReturnUnsuccessfulResult()
    {
        // Arrange & Act
        PasswordResetCompletionResult result =
            PasswordResetCompletionResult.Unavailable();

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccessful, Is.False);

            Assert.That(
                result.Outcome,
                Is.EqualTo(
                    PasswordResetCompletionOutcome.Unavailable));

            Assert.That(
                result.Message,
                Is.EqualTo(
                    "Resetovanje lozinke trenutno nije dostupno."));

            Assert.That(result.PasswordErrors, Is.Empty);
        });
    }

    [Test]
    public void InvalidPassword_PolicyViolations_ShouldPreserveErrors()
    {
        // Arrange
        string[] errors =
        [
            "Lozinka je prekratka.",
            "Lozinka mora sadrzati broj."
        ];

        // Act
        PasswordResetCompletionResult result =
            PasswordResetCompletionResult.InvalidPassword(
                errors);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccessful, Is.False);

            Assert.That(
                result.Outcome,
                Is.EqualTo(
                    PasswordResetCompletionOutcome.InvalidPassword));

            Assert.That(
                result.Message,
                Is.EqualTo(
                    "Nova lozinka ne ispunjava bezbednosne zahteve."));

            Assert.That(
                result.PasswordErrors,
                Is.EqualTo(errors));
        });
    }

    [Test]
    public void InvalidPassword_SourceCollectionModified_ShouldPreserveOriginalErrors()
    {
        // Arrange
        List<string> errors =
        [
            "Original password validation error."
        ];

        PasswordResetCompletionResult result =
            PasswordResetCompletionResult.InvalidPassword(
                errors);

        // Act
        errors[0] = "Modified error.";

        errors.Add("Additional error.");

        // Assert
        Assert.That(
            result.PasswordErrors,
            Is.EqualTo(
                new[]
                {
                    "Original password validation error."
                }));
    }

    [Test]
    public void InvalidPassword_MutableInputArray_ShouldCreateIndependentCopy()
    {
        // Arrange
        string[] errors =
        [
            "Original error."
        ];

        PasswordResetCompletionResult result =
            PasswordResetCompletionResult.InvalidPassword(
                errors);

        // Act
        errors[0] = "Modified error.";

        // Assert
        Assert.That(
            result.PasswordErrors,
            Is.EqualTo(
                new[]
                {
                    "Original error."
                }));
    }

    [Test]
    public void InvalidPassword_ErrorCollection_ShouldBeReadOnly()
    {
        // Arrange
        string[] errors =
        [
            "Password validation error."
        ];

        // Act
        PasswordResetCompletionResult result =
            PasswordResetCompletionResult.InvalidPassword(
                errors);

        // Assert
        Assert.That(
            result.PasswordErrors,
            Is.InstanceOf<ICollection<string>>());

        if (result.PasswordErrors is ICollection<string> collection)
        {
            Assert.That(collection.IsReadOnly, Is.True);
        }
    }

    [Test]
    public void Outcome_DefaultValue_ShouldRepresentRejection()
    {
        // Arrange & Act
        PasswordResetCompletionOutcome outcome = default;

        // Assert
        Assert.That(
            outcome,
            Is.EqualTo(
                PasswordResetCompletionOutcome.Rejected));
    }
}
