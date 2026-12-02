using Platform.Identity.Services.Credentials;

namespace Platform.Identity.Tests.Services.Credentials;

/// <summary>IDN-01: the password rules, without a database.</summary>
[TestFixture]
[Category("IDN-01")]
public sealed class PasswordPolicyTests
{
    private readonly PasswordPolicy _policy = new();

    [TestCase("Str0ng-Password!2026")]
    [TestCase("Aa1!aaaaaaaa")]
    public void Check_StrongPassword_ShouldReturnNoErrors(string password)
    {
        // Act
        var errors = _policy.Check(password);

        // Assert
        Assert.That(errors, Is.Empty);
    }

    [TestCase(null)]
    [TestCase("")]
    public void Check_MissingPassword_ShouldReturnOnlyTheRequiredError(string? password)
    {
        // Act
        var errors = _policy.Check(password);

        // Assert
        Assert.That(errors, Is.EqualTo(new[] { "Lozinka je obavezna." }));
    }

    [TestCase("Aa1!aaaaaaa", "najmanje")]                 // 11 characters
    [TestCase("alllowercase-password-123", "veliko slovo")]
    [TestCase("NO-LOWERCASE-PASS-1!", "malo slovo")]
    [TestCase("NoDigits-Password!!", "broj")]
    [TestCase("NoSpecialCharacter2026", "specijalan znak")]
    public void Check_PasswordBreakingOneRule_ShouldReturnThatRule(string password, string expectedRule)
    {
        // Act
        var errors = _policy.Check(password);

        // Assert
        Assert.That(errors, Has.Count.EqualTo(1));
        Assert.That(errors.Single(), Does.Contain(expectedRule));
    }

    [Test]
    public void Check_PasswordOfExactlyMaxLength_ShouldReturnNoErrors()
    {
        // Arrange
        var password = "Aa1!" + new string('x', PasswordPolicy.MaxLength - 4);

        // Act
        var errors = _policy.Check(password);

        // Assert
        Assert.That(errors, Is.Empty);
    }

    [Test]
    public void Check_PasswordLongerThanMaxLength_ShouldReturnOnlyTheLengthError()
    {
        // Arrange
        var password = "Aa1!" + new string('x', PasswordPolicy.MaxLength - 3);

        // Act
        var errors = _policy.Check(password);

        // Assert
        Assert.That(errors, Has.Count.EqualTo(1));
        Assert.That(errors.Single(), Does.Contain("najviše"));
    }
}