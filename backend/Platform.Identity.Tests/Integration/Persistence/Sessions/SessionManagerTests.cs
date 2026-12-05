using Platform.Identity.Enums;
using Platform.Identity.Models.Sessions;
using Platform.Identity.Tests.Helpers;

namespace Platform.Identity.Tests.Integration.Persistence.Sessions;

/// <summary>
/// IDN-02 / IDN-07: <c>SessionManager</c> revoke and list queries against the real identity.sessions table
/// (PostgreSQL, Testcontainers). The class host replaces only the clock, with a Moq mock.
/// </summary>
[TestFixture]
[NonParallelizable]
[Category("IDN-02")]
[Category("IDN-07")]
public sealed class SessionManagerTests : SessionClockIntegrationTestBase
{
    [Test]
    public async Task RevokeSession_OwnedAndForeignHandles_ShouldRevokeOnlyTheOwnedSession()
    {
        // Arrange
        var ownerUserId = await AddUserAsync();
        var otherUserId = await AddUserAsync();
        var (revokedToken, revoked) = await CreateSessionAsync(ownerUserId);
        var (otherOwnerToken, _) = await CreateSessionAsync(ownerUserId);
        var (foreignToken, foreign) = await CreateSessionAsync(otherUserId);

        // Act
        var ownedResult = await InRequestAsync(manager => manager.RevokeSession(ownerUserId, revoked.SessionHandle));
        var foreignResult = await InRequestAsync(manager => manager.RevokeSession(ownerUserId, foreign.SessionHandle));

        // Assert
        Assert.That(ownedResult, Is.True);
        Assert.That(foreignResult, Is.False);
        Assert.That(await ValidateAsync(revokedToken), Is.Null);
        Assert.That(await ValidateAsync(otherOwnerToken), Is.Not.Null);
        Assert.That(await ValidateAsync(foreignToken), Is.Not.Null);
    }

    // Ported from main (IDN-03): the count is part of the ISessionManager contract, and only this test notices an
    // already revoked session being counted (or its RevokedAt overwritten) by RevokeAllForUser.
    [Test]
    [Category("IDN-03")]
    public async Task RevokeAllForUser_AlreadyRevokedAndForeignSessions_ShouldRevokeOnlyTheActiveSessionsOfTheUser()
    {
        // Arrange
        var userId = await AddUserAsync();
        var otherUserId = await AddUserAsync();
        var (_, active) = await CreateSessionAsync(userId);
        var (_, secondActive) = await CreateSessionAsync(userId);
        var (_, alreadyRevoked) = await CreateSessionAsync(userId);
        var (_, foreign) = await CreateSessionAsync(otherUserId);
        await InRequestAsync(manager => manager.RevokeSession(userId, alreadyRevoked.SessionHandle));
        Advance(TimeSpan.FromMinutes(15));

        // Act
        var count = await InRequestAsync(manager => manager.RevokeAllForUser(userId, "test"));

        // Assert
        Assert.That(count, Is.EqualTo(2));
        Assert.That((await ReadSavedAsync(active.Id)).RevokedAt, Is.EqualTo(Now));
        Assert.That((await ReadSavedAsync(secondActive.Id)).RevokedAt, Is.EqualTo(Now));
        Assert.That((await ReadSavedAsync(alreadyRevoked.Id)).RevokedAt, Is.EqualTo(Start));
        Assert.That((await ReadSavedAsync(foreign.Id)).RevokedAt, Is.Null);
    }

    [Test]
    public async Task ListForUser_RevokedExpiredAndForeignSessions_ShouldReturnOnlyTheActiveSessionOfTheUser()
    {
        // Arrange
        var requestedUserId = await AddUserAsync();
        var otherUserId = await AddUserAsync();

        // Active session for the requested user.
        var (_, requestedActive) = await CreateSessionAsync(requestedUserId);

        // Revoked session for the requested user.
        var (_, requestedRevoked) = await CreateSessionAsync(requestedUserId);
        await SessionTestData.RevokeAsync(requestedRevoked.Id);

        // Expired session for the requested user: its lifetime ends before the listing, its last request does
        // not reach the inactivity timeout, so only the absolute expiry can leave it out.
        await CreateSessionAsync(requestedUserId, lifetime: TimeSpan.FromMinutes(1));

        // Active session for another user.
        await CreateSessionAsync(otherUserId);

        Advance(TimeSpan.FromMinutes(2));

        // Act
        var result = await InRequestAsync(manager => manager.ListForUser(requestedUserId));

        // Assert
        Assert.That(result, Has.Count.EqualTo(1));
        Assert.That(result[0].Handle, Is.EqualTo(requestedActive.SessionHandle));
        Assert.That(result[0].CreatedAt, Is.EqualTo(requestedActive.CreatedAt));
        Assert.That(result[0].LastActivityAt, Is.EqualTo(requestedActive.LastActivityAt));
        Assert.That(result[0].ExpiresAt, Is.EqualTo(requestedActive.ExpiresAt));
    }

    [Test]
    [Category("IDN-06")]
    public async Task ListForUser_MfaPendingSession_ShouldLeaveItOut()
    {
        // Arrange
        var userId = await AddUserAsync();

        // Signed in with both factors: the user has access from this session.
        var (_, active) = await CreateSessionAsync(userId);

        // Password accepted, TOTP code not yet: no access from this session. It is well within its own
        // inactivity timeout (US-14), so only the AuthLevel filter can leave it out.
        await CreateSessionAsync(userId, AuthLevel.MfaPending);

        // Act
        var result = await InRequestAsync(manager => manager.ListForUser(userId));

        // Assert
        Assert.That(result.Select(session => session.Handle), Is.EqualTo(new[] { active.SessionHandle }));
    }

    [Test]
    public async Task ListForUser_UserWithoutSessions_ShouldReturnEmptyList()
    {
        // Arrange
        var requestedUserId = await AddUserAsync();
        var otherUserId = await AddUserAsync();
        await CreateSessionAsync(otherUserId);

        // Act
        var result = await InRequestAsync(manager => manager.ListForUser(requestedUserId));

        // Assert
        Assert.That(result, Is.Empty);
    }

    [Test]
    public void SessionInfo_Properties_ShouldExposeNoTokenOrHash()
    {
        // Arrange
        var sessionInfoType = typeof(SessionInfo);

        // Act
        var propertyNames = sessionInfoType
            .GetProperties()
            .Select(property => property.Name.ToLowerInvariant());

        // Assert
        Assert.That(propertyNames, Has.None.Contains("token"));
        Assert.That(propertyNames, Has.None.Contains("hash"));
        Assert.That(propertyNames, Has.None.Contains("cookie"));
    }
}
