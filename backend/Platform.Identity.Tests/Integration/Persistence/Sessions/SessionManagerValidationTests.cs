using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Models.Sessions;
using Platform.Identity.Options.Sessions;
using Platform.Identity.Tests.Helpers;

namespace Platform.Identity.Tests.Integration.Persistence.Sessions;

/// <summary>
/// IDN-07: ValidateAsync runs on every protected request and reads the saved state of the session. The class host
/// replaces only the clock, with a Moq mock, and the timeouts are the ones the host really runs with.
/// </summary>
[TestFixture]
[NonParallelizable]
[Category("IDN-07")]
public sealed class SessionManagerValidationTests : SessionClockIntegrationTestBase
{
    private SessionOptions _options = null!;

    [OneTimeSetUp]
    public void ReadSessionOptions() => _options = GetService<IOptions<SessionOptions>>().Value;

    [Test]
    public async Task ValidateAsync_ActiveSession_ShouldReturnSession_AndUpdateLastActivity()
    {
        // Arrange
        var userId = await AddUserAsync();
        var (token, session) = await CreateSessionAsync(userId);
        Advance(TimeSpan.FromMinutes(5));

        // Act
        var result = await ValidateAsync(token);

        // Assert
        Assert.That(result, Is.EqualTo(new ValidateSession(session.SessionHandle, userId, AuthLevel.Active)));
        Assert.That((await ReadSavedAsync(session.Id)).LastActivityAt, Is.EqualTo(Now));
    }

    [Test]
    public async Task ValidateAsync_MfaPendingSession_ShouldReturnItWithItsLevel_SoThePolicyCanRefuseIt()
    {
        // Arrange
        var (token, _) = await CreateSessionAsync(await AddUserAsync(), AuthLevel.MfaPending);

        // Act
        var result = await ValidateAsync(token);

        // Assert
        Assert.That(result!.Level, Is.EqualTo(AuthLevel.MfaPending));
    }

    [Test]
    public async Task ValidateAsync_RevokedSession_ShouldReturnNull_AndKeepLastActivity()
    {
        // Arrange
        var (token, session) = await CreateSessionAsync(await AddUserAsync());
        await RevokeAsync(token);
        var activityBefore = (await ReadSavedAsync(session.Id)).LastActivityAt;
        Advance(TimeSpan.FromMinutes(5));

        // Act
        var result = await ValidateAsync(token);

        // Assert
        Assert.That(result, Is.Null);
        Assert.That((await ReadSavedAsync(session.Id)).LastActivityAt, Is.EqualTo(activityBefore));
    }

    [Test]
    public async Task ValidateAsync_SessionRevokedAfterItWasUsed_ShouldReturnNullOnTheNextRequest()
    {
        // Arrange
        // Same token, another tab or a copy of the token: the check always reads the saved state.
        var (token, _) = await CreateSessionAsync(await AddUserAsync());
        Assert.That(await ValidateAsync(token), Is.Not.Null);
        await RevokeAsync(token);

        // Act
        var result = await ValidateAsync(token);

        // Assert
        Assert.That(result, Is.Null);
    }

    [Test]
    public async Task ValidateAsync_SessionAtItsExpiryTime_ShouldReturnNull()
    {
        // Arrange
        var (token, _) = await CreateSessionAsync(await AddUserAsync(), lifetime: _options.AbsoluteLifetime);
        await KeepActiveUntilAsync(token, Start + _options.AbsoluteLifetime);

        // Act
        var result = await ValidateAsync(token);

        // Assert
        Assert.That(result, Is.Null);
    }

    [Test]
    public async Task ValidateAsync_SessionJustBeforeItsExpiry_ShouldReturnSession()
    {
        // Arrange
        var (token, _) = await CreateSessionAsync(await AddUserAsync(), lifetime: _options.AbsoluteLifetime);
        await KeepActiveUntilAsync(token, Start + _options.AbsoluteLifetime - TimeSpan.FromSeconds(1));

        // Act
        var result = await ValidateAsync(token);

        // Assert
        Assert.That(result, Is.Not.Null);
    }

    [Test]
    public async Task ListForUser_SessionJustBeforeItsExpiry_ShouldListIt()
    {
        // Arrange
        var userId = await AddUserAsync();
        var (_, session) = await CreateSessionAsync(userId, lifetime: _options.AbsoluteLifetime);
        await MoveToWithRecentActivityAsync(session, Start + _options.AbsoluteLifetime - TimeSpan.FromSeconds(1));

        // Act
        var listed = await InRequestAsync(manager => manager.ListForUser(userId));

        // Assert
        Assert.That(listed.Select(info => info.Handle), Is.EqualTo(new[] { session.SessionHandle }));
    }

    [Test]
    public async Task ListForUser_SessionAtItsExpiryTime_ShouldLeaveItOut()
    {
        // Arrange
        var userId = await AddUserAsync();
        var (_, session) = await CreateSessionAsync(userId, lifetime: _options.AbsoluteLifetime);
        await MoveToWithRecentActivityAsync(session, Start + _options.AbsoluteLifetime);

        // Act
        var listed = await InRequestAsync(manager => manager.ListForUser(userId));

        // Assert
        Assert.That(listed, Is.Empty);
    }

    [Test]
    public async Task RevokeSession_OwnedSession_ShouldStampRevokedAtFromTheClock()
    {
        // Arrange
        var userId = await AddUserAsync();
        var (_, session) = await CreateSessionAsync(userId);
        Advance(TimeSpan.FromMinutes(10));

        // Act
        var revoked = await InRequestAsync(manager => manager.RevokeSession(userId, session.SessionHandle));

        // Assert
        Assert.That(revoked, Is.True);
        Assert.That((await ReadSavedAsync(session.Id)).RevokedAt, Is.EqualTo(Now));
    }

    [Test]
    public async Task RevokeAllForUser_UserWithTwoSessions_ShouldStampRevokedAtFromTheClock()
    {
        // Arrange
        var userId = await AddUserAsync();
        var (_, first) = await CreateSessionAsync(userId);
        var (_, second) = await CreateSessionAsync(userId);
        Advance(TimeSpan.FromMinutes(15));

        // Act
        var count = await InRequestAsync(manager => manager.RevokeAllForUser(userId, "test"));

        // Assert
        Assert.That(count, Is.EqualTo(2));
        Assert.That((await ReadSavedAsync(first.Id)).RevokedAt, Is.EqualTo(Now));
        Assert.That((await ReadSavedAsync(second.Id)).RevokedAt, Is.EqualTo(Now));
    }

    [Test]
    public async Task ValidateAsync_OneOfTwoSessionsRevoked_ShouldKeepTheOtherSessionValid()
    {
        // Arrange
        var userId = await AddUserAsync();
        var (revokedToken, _) = await CreateSessionAsync(userId);
        var (otherToken, _) = await CreateSessionAsync(userId);
        await RevokeAsync(revokedToken);

        // Act
        var revoked = await ValidateAsync(revokedToken);
        var other = await ValidateAsync(otherToken);

        // Assert
        Assert.That(revoked, Is.Null);
        Assert.That(other, Is.Not.Null);
    }

    [TestCase("unknown-token")]
    [TestCase("")]
    [TestCase("   ")]
    [TestCase("' OR '1'='1")]
    [TestCase("'; DROP TABLE sessions; --")]
    [TestCase("\0")]
    [TestCase("šđčćž-токен-🔒")]
    public async Task ValidateAsync_UnknownBlankOrMaliciousToken_ShouldReturnNull(string token)
    {
        // Arrange
        await CreateSessionAsync(await AddUserAsync());

        // Act
        var result = await ValidateAsync(token);

        // Assert
        Assert.That(result, Is.Null);
    }

    [Test]
    public async Task ValidateAsync_VeryLongToken_ShouldReturnNull()
    {
        // Arrange
        await CreateSessionAsync(await AddUserAsync());

        // Act
        var result = await ValidateAsync(new string('a', 100_000));

        // Assert
        Assert.That(result, Is.Null);
    }

    [Test]
    public async Task ValidateAsync_TokenWithChangedCaseOrExtraCharacter_ShouldReturnNull()
    {
        // Arrange
        var (token, _) = await CreateSessionAsync(await AddUserAsync());

        // Act & Assert
        Assert.That(await ValidateAsync(token.ToUpperInvariant()), Is.Null);
        Assert.That(await ValidateAsync(token + "x"), Is.Null);
        Assert.That(await ValidateAsync(token[..^1]), Is.Null);
    }

    // US-14: an MfaPending session has its own, shorter inactivity timeout (5 minutes by default).

    [Test]
    [Category("US-14")]
    public async Task ValidateAsync_MfaPendingSessionJustBeforeItsTimeout_ShouldReturnSession()
    {
        // Arrange
        var (token, _) = await CreateSessionAsync(await AddUserAsync(), AuthLevel.MfaPending);
        Advance(_options.MfaPendingTimeout - TimeSpan.FromSeconds(1));

        // Act
        var validated = await ValidateAsync(token);

        // Assert
        Assert.That(validated, Is.Not.Null);
    }

    [Test]
    [Category("US-14")]
    public async Task ValidateAsync_MfaPendingSessionAtExactlyItsTimeout_ShouldReturnNull()
    {
        // Arrange
        var (token, _) = await CreateSessionAsync(await AddUserAsync(), AuthLevel.MfaPending);
        Advance(_options.MfaPendingTimeout);

        // Act
        var validated = await ValidateAsync(token);

        // Assert
        Assert.That(validated, Is.Null);
    }

    [Test]
    [Category("US-14")]
    public async Task ValidateAsync_MfaPendingSessionPastItsTimeout_ShouldReturnNull()
    {
        // Arrange
        var (token, _) = await CreateSessionAsync(await AddUserAsync(), AuthLevel.MfaPending);
        Advance(_options.MfaPendingTimeout + TimeSpan.FromMinutes(1));

        // Act
        var validated = await ValidateAsync(token);

        // Assert
        Assert.That(validated, Is.Null);
    }

    [Test]
    [Category("US-14")]
    public async Task ValidateAsync_ActiveSessionPastItsActivityTimeout_ShouldReturnNull_AndRevokeIt()
    {
        // Arrange
        // A request after one minute moves LastActivityAt, so the timeout counts from that request.
        var (token, session) = await CreateSessionAsync(await AddUserAsync());
        Advance(TimeSpan.FromMinutes(1));
        Assert.That(await ValidateAsync(token), Is.Not.Null);
        Advance(_options.ActivityTimeout);

        // Act
        var validated = await ValidateAsync(token);

        // Assert
        Assert.That(validated, Is.Null);
        Assert.That((await ReadSavedAsync(session.Id)).RevokedAt, Is.EqualTo(Now));
    }

    // Each request moves LastActivityAt, so the inactivity timeout never ends the session before its absolute
    // lifetime does. The session is validated on the way and left untouched at the target time itself.
    private async Task KeepActiveUntilAsync(string token, DateTimeOffset target)
    {
        var step = _options.ActivityTimeout - TimeSpan.FromMinutes(1);
        while (Now + step < target)
        {
            Advance(step);
            Assert.That(await ValidateAsync(token), Is.Not.Null, $"the session ended early, at {Now:O}");
        }

        SetNow(target);
    }

    // ListForUser records no activity, so the last request is set by hand to keep the listing about the expiry only.
    private async Task MoveToWithRecentActivityAsync(Session session, DateTimeOffset target)
    {
        SetNow(target);
        await SessionTestData.SetLastActivityAsync(Host, session.Id, target);
    }

    // The session is revoked in its own request, the way a logout of another tab would do.
    private async Task RevokeAsync(string token)
    {
        await using var scope = Host.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ISessionStore>()
            .RevokeByTokenAsync(token, CancellationToken.None);
    }
}
