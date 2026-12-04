using Platform.Identity.Enums;
using Platform.Identity.Options.Mfa;
using Platform.Identity.Services.Mfa;

namespace Platform.Identity.Tests.Services.Mfa;

[TestFixture]
[Category("US-19")]
public sealed class RoleMfaPolicyTests
{
    private RoleMfaPolicy _policy = null!;

    [SetUp]
    public void SetUp()
    {
        _policy = PolicyFor("Administrator", "Teacher");
    }

    [Test]
    public void IsRequiredFor_AdministratorInList_ReturnsTrue()
    {
        // Arrange: _policy lists Administrator and Teacher (SetUp).

        // Act
        var result = _policy.IsRequiredFor(AccountRole.Administrator);

        // Assert
        Assert.That(result, Is.True);
    }

    [Test]
    public void IsRequiredFor_StudentNotInList_ReturnsFalse()
    {
        // Arrange: _policy lists Administrator and Teacher (SetUp).

        // Act
        var result = _policy.IsRequiredFor(AccountRole.Student);

        // Assert
        Assert.That(result, Is.False);
    }

    [Test]
    public void IsRequiredFor_TeacherInList_ReturnsTrue()
    {
        // Arrange: _policy lists Administrator and Teacher (SetUp).

        // Act
        var result = _policy.IsRequiredFor(AccountRole.Teacher);

        // Assert
        Assert.That(result, Is.True);
    }

    [Test]
    public void IsRequiredFor_EmptyList_ReturnsFalse()
    {
        // Arrange
        var policy = PolicyFor();

        // Act
        var result = policy.IsRequiredFor(AccountRole.Administrator);

        // Assert
        Assert.That(result, Is.False);
    }

    private static RoleMfaPolicy PolicyFor(params string[] roles) =>
        new(Microsoft.Extensions.Options.Options.Create(new MfaPolicyOptions { RequiredForRoles = [.. roles] }));
}
