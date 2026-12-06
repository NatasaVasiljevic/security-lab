using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Api.Security.IdentityAccess;

namespace Platform.Identity.Tests.Controllers;

[TestFixture]
[Category("IDN-04")]
public sealed class PasswordAccessPolicyTests
{
    [TestCase(IdentityAccessActions.PasswordResetRequest)]
    [TestCase(IdentityAccessActions.PasswordResetComplete)]
    public async Task Evaluate_ResetActionWithoutSubject_ShouldAllow(
        string action)
    {
        // Arrange
        PasswordResetAccessPolicy policy = new();

        AccessRequest request = new(
            default,
            action,
            default,
            "password-reset");

        // Act
        bool allowed = await policy.EvaluateAsync(request);

        // Assert
        Assert.That(allowed, Is.True);
    }

    [TestCase(IdentityAccessActions.PasswordResetRequest)]
    [TestCase(IdentityAccessActions.PasswordResetComplete)]
    public async Task Evaluate_ResetActionWithResource_ShouldDeny(
        string action)
    {
        // Arrange
        PasswordResetAccessPolicy policy = new();

        AccessRequest request = new(
            default,
            action,
            new ResourceRef(
                "account",
                Guid.NewGuid().ToString("D")),
            "unexpected-resource");

        // Act
        bool allowed = await policy.EvaluateAsync(request);

        // Assert
        Assert.That(allowed, Is.False);
    }

    [TestCase(IdentityAccessActions.Login)]
    [TestCase(IdentityAccessActions.PasswordChange)]
    [TestCase("")]
    [TestCase("identity.unknown")]
    public async Task Evaluate_UnexpectedResetAction_ShouldDeny(
        string action)
    {
        // Arrange
        PasswordResetAccessPolicy policy = new();

        AccessRequest request = new(
            default,
            action,
            default,
            "unexpected-action");

        // Act
        bool allowed = await policy.EvaluateAsync(request);

        // Assert
        Assert.That(allowed, Is.False);
    }

    [TestCase(AccountState.Active, true)]
    [TestCase(AccountState.Blocked, false)]
    [TestCase(AccountState.Archived, false)]
    public async Task Evaluate_ChangeActionWithAccountState_ShouldReturnExpectedDecision(
        AccountState state,
        bool expected)
    {
        // Arrange
        PasswordChangeAccessPolicy policy = new();

        AccessRequest request = new(
            new SubjectRef(
                Guid.NewGuid().ToString("D"),
                state),
            IdentityAccessActions.PasswordChange,
            default,
            "account-state");

        // Act
        bool allowed = await policy.EvaluateAsync(request);

        // Assert
        Assert.That(allowed, Is.EqualTo(expected));
    }

    [Test]
    public async Task Evaluate_ChangeActionWithoutSubject_ShouldDeny()
    {
        // Arrange
        PasswordChangeAccessPolicy policy = new();

        AccessRequest request = new(
            default,
            IdentityAccessActions.PasswordChange,
            default,
            "missing-subject");

        // Act
        bool allowed = await policy.EvaluateAsync(request);

        // Assert
        Assert.That(allowed, Is.False);
    }

    [TestCase("")]
    [TestCase("invalid-guid")]
    [TestCase("00000000-0000-0000-0000-000000000000")]
    public async Task Evaluate_ChangeActionWithInvalidSubjectId_ShouldDeny(
        string subjectId)
    {
        // Arrange
        PasswordChangeAccessPolicy policy = new();

        AccessRequest request = new(
            new SubjectRef(
                subjectId,
                AccountState.Active),
            IdentityAccessActions.PasswordChange,
            default,
            "invalid-subject");

        // Act
        bool allowed = await policy.EvaluateAsync(request);

        // Assert
        Assert.That(allowed, Is.False);
    }

    [Test]
    public async Task Evaluate_ChangeActionWithResource_ShouldDeny()
    {
        // Arrange
        PasswordChangeAccessPolicy policy = new();

        AccessRequest request = new(
            new SubjectRef(
                Guid.NewGuid().ToString("D"),
                AccountState.Active),
            IdentityAccessActions.PasswordChange,
            new ResourceRef(
                "account",
                Guid.NewGuid().ToString("D")),
            "unexpected-resource");

        // Act
        bool allowed = await policy.EvaluateAsync(request);

        // Assert
        Assert.That(allowed, Is.False);
    }

    [TestCase(IdentityAccessActions.Login)]
    [TestCase(IdentityAccessActions.PasswordResetRequest)]
    [TestCase(IdentityAccessActions.PasswordResetComplete)]
    [TestCase("identity.unknown")]
    public async Task Evaluate_UnexpectedChangeAction_ShouldDeny(
        string action)
    {
        // Arrange
        PasswordChangeAccessPolicy policy = new();

        AccessRequest request = new(
            new SubjectRef(
                Guid.NewGuid().ToString("D"),
                AccountState.Active),
            action,
            default,
            "unexpected-action");

        // Act
        bool allowed = await policy.EvaluateAsync(request);

        // Assert
        Assert.That(allowed, Is.False);
    }
}