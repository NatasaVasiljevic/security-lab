using NUnit.Framework;
using Platform.Audit.Application;
using Platform.Audit.Contracts;
using static Platform.Audit.Tests.AuditDraftExamples;

namespace Platform.Audit.Tests;

/// <summary>IDN-01 (ADM-01, AUD-01, AUD-03): the account.created schema. Each case breaks or keeps one rule.</summary>
[TestFixture]
[Category("IDN-01")]
public sealed class AccountCreatedAuditContractTests
{
    private readonly AuditDraftValidator _validator = new();

    [Test]
    public void Validate_SuccessWithCreatedAccountAndAdministrator_ShouldAccept()
    {
        // Arrange
        var draft = AccountCreated();

        // Act
        var result = _validator.Validate(draft, UserContext);

        // Assert
        Assert.That(result, Is.EqualTo(AuditRejectionCode.None));
    }

    [TestCase("invalid_email")]
    [TestCase("weak_password")]
    [TestCase("identifier_taken")]
    public void Validate_FailureWithKnownReasonAndNoAccount_ShouldAccept(string reasonCode)
    {
        // Arrange
        var draft = AccountCreated(AuditOutcome.Failure, Details(("reasonCode", reasonCode)));

        // Act
        var result = _validator.Validate(draft, UserContext);

        // Assert
        Assert.That(result, Is.EqualTo(AuditRejectionCode.None));
    }

    [Test]
    public void Validate_SuccessWithoutResource_ShouldAccept()
    {
        // Arrange: the current schema makes the resource optional.
        // The Identity producer always supplies the created account.
        var draft = AccountCreated() with { Resource = null };

        // Act
        var result = _validator.Validate(draft, UserContext);

        // Assert
        Assert.That(result, Is.EqualTo(AuditRejectionCode.None));
    }

    [Test]
    public void Validate_FailureWithUnknownReason_ShouldRejectValue()
    {
        // Arrange
        var draft = AccountCreated(AuditOutcome.Failure, Details(("reasonCode", "something_else")));

        // Act
        var result = _validator.Validate(draft, UserContext);

        // Assert
        Assert.That(result, Is.EqualTo(AuditRejectionCode.InvalidDetailValue));
    }

    [Test]
    public void Validate_FailureWithoutReason_ShouldRejectValue()
    {
        // Arrange
        var draft = AccountCreated(AuditOutcome.Failure);

        // Act
        var result = _validator.Validate(draft, UserContext);

        // Assert
        Assert.That(result, Is.EqualTo(AuditRejectionCode.InvalidDetailValue));
    }

    [Test]
    public void Validate_SuccessWithReason_ShouldRejectUnknownKey()
    {
        // Arrange
        var draft = AccountCreated(details: Details(("reasonCode", "identifier_taken")));

        // Act
        var result = _validator.Validate(draft, UserContext);

        // Assert
        Assert.That(result, Is.EqualTo(AuditRejectionCode.UnknownDetailKey));
    }

    [Test]
    public void Validate_DetailWithTheTypedEmail_ShouldRejectUnknownKey()
    {
        // Arrange: AUD-03, the typed e-mail has no place in the record.
        var draft = AccountCreated(details: Details(("email", "someone@example.com")));

        // Act
        var result = _validator.Validate(draft, UserContext);

        // Assert
        Assert.That(result, Is.EqualTo(AuditRejectionCode.UnknownDetailKey));
    }

    [Test]
    public void Validate_SuccessFromAnonymousActor_ShouldRejectContext()
    {
        // Arrange: only an authenticated administrator creates accounts.
        var draft = AccountCreated();

        // Act
        var result = _validator.Validate(draft, AnonymousContext);

        // Assert
        Assert.That(result, Is.EqualTo(AuditRejectionCode.InvalidContext));
    }

    [Test]
    public void Validate_CourseGiven_ShouldRejectCourseNotAllowed()
    {
        // Arrange
        var draft = AccountCreated() with { CourseId = CourseId };

        // Act
        var result = _validator.Validate(draft, UserContext);

        // Assert
        Assert.That(result, Is.EqualTo(AuditRejectionCode.CourseNotAllowed));
    }
}