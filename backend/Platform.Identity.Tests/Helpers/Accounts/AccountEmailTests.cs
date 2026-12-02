using Platform.Identity.Helpers.Accounts;

namespace Platform.Identity.Tests.Helpers.Accounts;

/// <summary>IDN-01: the e-mail is the account identifier, so it is normalized like login does and checked strictly.</summary>
[TestFixture]
[Category("IDN-01")]
public sealed class AccountEmailTests
{
    [TestCase("  Mixed.Case@Example.COM  ", "mixed.case@example.com")]
    [TestCase(null, "")]
    public void Normalize_AnyInput_ShouldTrimAndLowerCase(string? input, string expected)
    {
        // Act
        var normalized = AccountEmail.Normalize(input);

        // Assert
        Assert.That(normalized, Is.EqualTo(expected));
    }

    [TestCase("user@example.com")]
    [TestCase("first.last+tag@sub.example.org")]
    public void IsValid_PlainAddress_ShouldReturnTrue(string email)
    {
        // Act & Assert
        Assert.That(AccountEmail.IsValid(email), Is.True);
    }

    [TestCase("")]
    [TestCase("not-an-email")]
    [TestCase("a@")]
    [TestCase("@example.com")]
    [TestCase("two@@example.com")]
    [TestCase("name <named@example.com>")]
    [TestCase("named​@example.com")]
    [TestCase("tab\t@example.com")]
    public void IsValid_MalformedOrDisguisedAddress_ShouldReturnFalse(string email)
    {
        // Act & Assert
        Assert.That(AccountEmail.IsValid(email), Is.False);
    }

    [Test]
    public void IsValid_AddressLongerThanMaxLength_ShouldReturnFalse()
    {
        // Arrange: 255 characters, otherwise a valid address.
        var email = new string('a', 64) + "@" + new string('b', 63) + "." + new string('c', 63) + "."
                    + new string('d', 58) + ".com";

        // Act & Assert
        Assert.That(email.Length, Is.EqualTo(AccountEmail.MaxLength + 1));
        Assert.That(AccountEmail.IsValid(email), Is.False);
    }
}