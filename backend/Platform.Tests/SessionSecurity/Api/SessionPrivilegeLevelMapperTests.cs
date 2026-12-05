using Platform.Api.Modules.SessionSecurity.Sessions;
using Platform.Identity.Enums;
using Platform.SessionSecurity.Domain;

// IDN-11 TIM 09
namespace Platform.Tests.SessionSecurity.Api;

[TestFixture]
public sealed class SessionPrivilegeLevelMapperTests
{
    // Not defined in either enum.
    private const int UndefinedLevel = 42;

    [Test]
    public void TryToIdentity_WhenLevelIsPreAuthentication_ReturnsFalse()
    {
        Assert.That(
            SessionPrivilegeLevelMapper.TryToIdentity(SessionPrivilegeLevel.PreAuthentication, out _),
            Is.False);
    }

    [Test]
    public void TryToIdentity_WhenLevelIsUndefined_ReturnsFalse()
    {
        Assert.That(
            SessionPrivilegeLevelMapper.TryToIdentity((SessionPrivilegeLevel)UndefinedLevel, out _),
            Is.False);
    }

    [Test]
    public void TryToCore_WhenLevelIsUndefined_ReturnsFalse()
    {
        Assert.That(SessionPrivilegeLevelMapper.TryToCore((AuthLevel)UndefinedLevel, out _), Is.False);
    }

    [Test]
    public void TryToCore_WhenMfaPending_ReturnsPreAuthentication()
    {
        var mapped = SessionPrivilegeLevelMapper.TryToCore(AuthLevel.MfaPending, out var level);

        Assert.Multiple(() =>
        {
            Assert.That(mapped, Is.True);
            Assert.That(level, Is.EqualTo(SessionPrivilegeLevel.PreAuthentication));
        });
    }

    [Test]
    public void TryToCore_WhenActive_ReturnsAuthenticated()
    {
        var mapped = SessionPrivilegeLevelMapper.TryToCore(AuthLevel.Active, out var level);

        Assert.Multiple(() =>
        {
            Assert.That(mapped, Is.True);
            Assert.That(level, Is.EqualTo(SessionPrivilegeLevel.Authenticated));
        });
    }

    [Test]
    public void TryToIdentity_WhenAuthenticated_ReturnsActive()
    {
        var mapped = SessionPrivilegeLevelMapper.TryToIdentity(SessionPrivilegeLevel.Authenticated, out var level);

        Assert.Multiple(() =>
        {
            Assert.That(mapped, Is.True);
            Assert.That(level, Is.EqualTo(AuthLevel.Active));
        });
    }

    // D3: Identity has no level above Active, so Elevated is stored as Active (documented limitation).
    [Test]
    public void TryToIdentity_WhenElevated_ReturnsActive()
    {
        var mapped = SessionPrivilegeLevelMapper.TryToIdentity(SessionPrivilegeLevel.Elevated, out var level);

        Assert.Multiple(() =>
        {
            Assert.That(mapped, Is.True);
            Assert.That(level, Is.EqualTo(AuthLevel.Active));
        });
    }
}
