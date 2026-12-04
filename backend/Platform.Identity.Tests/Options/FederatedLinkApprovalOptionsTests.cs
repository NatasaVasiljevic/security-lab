using Platform.Identity.Entities;
using Platform.Identity.Options.Federation;

namespace Platform.Identity.Tests.Options;

[TestFixture]
[Category("IDN-08")]
public sealed class FederatedLinkApprovalOptionsTests
{
    private const string Issuer = "https://idp.example.test/realms/security-lab";
    private const string Subject = "3f6c0a52-7d1e-4b8a-9c2f-000000000001";

    private static readonly Guid AccountId = Guid.Parse("44444444-4444-4444-4444-444444444444");

    private readonly FederatedLinkApprovalOptionsValidator _validator = new();

    [Test]
    public void Validate_NoApprovedLinks_Succeeds()
    {
        // Arrange
        var options = new FederatedLinkApprovalOptions();

        // Act
        var result = _validator.Validate(null, options);

        // Assert
        Assert.That(result.Succeeded, Is.True);
    }

    [Test]
    public void Validate_ValidApprovedLink_Succeeds()
    {
        // Arrange
        var options = OptionsWith(Link(AccountId, Issuer, Subject));

        // Act
        var result = _validator.Validate(null, options);

        // Assert
        Assert.That(result.Succeeded, Is.True);
    }

    [Test]
    public void Validate_EmptyAccountId_Fails()
    {
        // Arrange
        var options = OptionsWith(Link(Guid.Empty, Issuer, Subject));

        // Act
        var result = _validator.Validate(null, options);

        // Assert
        Assert.That(result.Failed, Is.True);
        Assert.That(result.FailureMessage, Does.Contain("AccountId"));
    }

    [TestCase("")]
    [TestCase("   ")]
    public void Validate_MissingIssuer_Fails(string issuer)
    {
        // Arrange
        var options = OptionsWith(Link(AccountId, issuer, Subject));

        // Act
        var result = _validator.Validate(null, options);

        // Assert
        Assert.That(result.Failed, Is.True);
        Assert.That(result.FailureMessage, Does.Contain("Issuer"));
    }

    [Test]
    public void Validate_TooLongSubject_Fails()
    {
        // Arrange
        var subject = new string('s', ExternalLogin.MaxSubjectLength + 1);
        var options = OptionsWith(Link(AccountId, Issuer, subject));

        // Act
        var result = _validator.Validate(null, options);

        // Assert
        Assert.That(result.Failed, Is.True);
        Assert.That(result.FailureMessage, Does.Contain("Subject"));
    }

    [Test]
    public void Validate_SameIdentityApprovedTwice_Fails()
    {
        // Arrange
        var options = OptionsWith(
            Link(AccountId, Issuer, Subject),
            Link(Guid.NewGuid(), Issuer, Subject));

        // Act
        var result = _validator.Validate(null, options);

        // Assert
        Assert.That(result.Failed, Is.True);
    }

    [Test]
    public void Validate_TwoIdentitiesOfOneIssuerForOneAccount_Fails()
    {
        // Arrange
        var options = OptionsWith(
            Link(AccountId, Issuer, Subject),
            Link(AccountId, Issuer, "another-subject"));

        // Act
        var result = _validator.Validate(null, options);

        // Assert
        Assert.That(result.Failed, Is.True);
    }

    private static FederatedLinkApprovalOptions OptionsWith(params ApprovedExternalLink[] links) =>
        new() { ApprovedLinks = [.. links] };

    private static ApprovedExternalLink Link(Guid accountId, string issuer, string subject) =>
        new() { AccountId = accountId, Issuer = issuer, Subject = subject };
}