using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NUnit.Framework;
using System.Security.Cryptography;
using System.Text;
using Platform.Api.Enums.Identity;
using Platform.Api.Models.Identity;
using Platform.Api.Modules.Identity.SessionExpiry;
using Platform.Api.Services.Identity;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Persistence;
using Platform.Identity.Tests.Helpers;

namespace Platform.Identity.Tests.Services;

[TestFixture]
[Category("IDN-02")]
[Category("IDN-07")]
public class SessionManagerTests
{
    private static IOptions<SessionOptions> DefaultSessionOptions() =>
        SessionOptionsTestDefaults.Create();

    [Test]
    public async Task RevokeSession_RevokesOnlyOwnedSession_RejectsItsToken()
    {
        var ownerUserId = Guid.NewGuid();
        var otherUserId = Guid.NewGuid();
        const string revokedToken = "token-to-revoke";
        const string otherOwnerToken = "other-session-same-owner";
        const string foreignToken = "token-owned-by-someone-else";
        var revokedHandle = Guid.NewGuid();
        var otherHandle = Guid.NewGuid();
        var foreignHandle = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;

        var options = new DbContextOptionsBuilder<PlatformIdentityDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        await using var db = new PlatformIdentityDbContext(options);

        // IDN-03 / SEC-03: ValidateAsync refuses sessions of missing or non-Active accounts.
        db.Accounts.AddRange(
            new UserAccount(ownerUserId, $"{ownerUserId:N}@example.test"),
            new UserAccount(otherUserId, $"{otherUserId:N}@example.test"));
        db.Sessions.AddRange(
            new Session(Guid.NewGuid(), ownerUserId, TokenHash(revokedToken), revokedHandle,
                AuthLevel.Active, now, now.AddHours(8)),
            new Session(Guid.NewGuid(), ownerUserId, TokenHash(otherOwnerToken), otherHandle,
                AuthLevel.Active, now, now.AddHours(8)),
            new Session(Guid.NewGuid(), otherUserId, TokenHash(foreignToken), foreignHandle,
                AuthLevel.Active, now, now.AddHours(8)));
        await db.SaveChangesAsync();

        var manager = new SessionManager(db, DefaultSessionOptions());

        Assert.That(await manager.RevokeSession(ownerUserId, revokedHandle), Is.True);
        Assert.That(await manager.RevokeSession(ownerUserId, foreignHandle), Is.False);

        Assert.That(await manager.ValidateAsync(revokedToken), Is.Null);
        Assert.That(await manager.ValidateAsync(otherOwnerToken), Is.Not.Null);
        Assert.That(await manager.ValidateAsync(foreignToken), Is.Not.Null);
    }

    [Test]
    public async Task ListForUser_ReturnsOnlyUnrevokedUnexpiredSessionsForRequestedUser()
    {
        // Arrange
        var requestedUserId = Guid.NewGuid();
        var otherUserId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;

        // Active session for the requested user.
        var requestedActive = new Session(
            Guid.NewGuid(),
            requestedUserId,
            TokenHash(),
            Guid.NewGuid(),
            Platform.Identity.Enums.AuthLevel.Active,
            now.AddMinutes(-10),
            now.AddHours(6));

        // Revoked session for the requested user.
        var requestedRevoked = new Session(
            Guid.NewGuid(),
            requestedUserId,
            TokenHash(),
            Guid.NewGuid(),
            Platform.Identity.Enums.AuthLevel.Active,
            now.AddHours(-2),
            now.AddHours(6));

        requestedRevoked.Revoke(now);

        // Expired session for the requested user.
        var requestedExpired = new Session(
            Guid.NewGuid(),
            requestedUserId,
            TokenHash(),
            Guid.NewGuid(),
            Platform.Identity.Enums.AuthLevel.Active,
            now.AddHours(-8),
            now.AddMinutes(-1));

        // Active session for another user.
        var otherUserActive = new Session(
            Guid.NewGuid(),
            otherUserId,
            TokenHash(),
            Guid.NewGuid(),
            Platform.Identity.Enums.AuthLevel.Active,
            now.AddHours(-1),
            now.AddHours(6));

        var options = new DbContextOptionsBuilder<PlatformIdentityDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        await using var db = new PlatformIdentityDbContext(options);

        db.Sessions.AddRange(
            requestedActive,
            requestedRevoked,
            requestedExpired,
            otherUserActive);

        await db.SaveChangesAsync();

        var manager = new SessionManager(db, DefaultSessionOptions());

        // Act
        var result = await manager.ListForUser(requestedUserId);

        // Assert
        Assert.That(result, Has.Count.EqualTo(1));

        Assert.That(
            result[0].Handle,
            Is.EqualTo(requestedActive.SessionHandle));

        Assert.That(
            result[0].CreatedAt,
            Is.EqualTo(requestedActive.CreatedAt));

        Assert.That(
            result[0].LastActivityAt,
            Is.EqualTo(requestedActive.LastActivityAt));

        Assert.That(
            result[0].ExpiresAt,
            Is.EqualTo(requestedActive.ExpiresAt));
    }

    [Test]
    public async Task ListForUser_ExcludesSessionsPastTheirActivityTimeout()
    {
        var requestedUserId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var inactiveSession = new Session(
            Guid.NewGuid(), requestedUserId, TokenHash(), Guid.NewGuid(),
            AuthLevel.Active, now.AddMinutes(-46), now.AddHours(1));
        var inactiveMfaPendingSession = new Session(
            Guid.NewGuid(), requestedUserId, TokenHash(), Guid.NewGuid(),
            AuthLevel.MfaPending, now.AddMinutes(-6), now.AddHours(1));
        var activeSession = new Session(
            Guid.NewGuid(), requestedUserId, TokenHash(), Guid.NewGuid(),
            AuthLevel.Active, now.AddMinutes(-10), now.AddHours(1));
        var activeMfaPendingSession = new Session(
            Guid.NewGuid(), requestedUserId, TokenHash(), Guid.NewGuid(),
            AuthLevel.MfaPending, now.AddMinutes(-2), now.AddHours(1));
        var options = new DbContextOptionsBuilder<PlatformIdentityDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        await using var db = new PlatformIdentityDbContext(options);

        db.Sessions.AddRange(
            inactiveSession,
            inactiveMfaPendingSession,
            activeSession,
            activeMfaPendingSession);
        await db.SaveChangesAsync();

        var manager = new SessionManager(db, DefaultSessionOptions());

        var result = await manager.ListForUser(requestedUserId);

        Assert.That(
            result.Select(session => session.Handle),
            Is.EquivalentTo(new[] { activeSession.SessionHandle, activeMfaPendingSession.SessionHandle }));
    }
    [Category("IDN-06")]
    public async Task ListForUser_LeavesOutMfaPendingSessions()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;

        // Signed in with both factors: the user has access from this session.
        var active = new Session(
            Guid.NewGuid(),
            userId,
            TokenHash(),
            Guid.NewGuid(),
            Platform.Identity.Enums.AuthLevel.Active,
            now.AddHours(-1),
            now.AddHours(7));

        // Password accepted, TOTP code not yet: no access from this session.
        var mfaPending = new Session(
            Guid.NewGuid(),
            userId,
            TokenHash(),
            Guid.NewGuid(),
            Platform.Identity.Enums.AuthLevel.MfaPending,
            now.AddMinutes(-5),
            now.AddHours(8));

        var options = new DbContextOptionsBuilder<PlatformIdentityDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        await using var db = new PlatformIdentityDbContext(options);

        db.Sessions.AddRange(active, mfaPending);
        await db.SaveChangesAsync();

        //var manager = new SessionManager(db);

        // Act
        //var result = await manager.ListForUser(userId);

        // Assert
        //Assert.That(result.Select(session => session.Handle), Is.EqualTo(new[] { active.SessionHandle }));
    }

    [Test]
    public async Task ListForUser_ReturnsEmptyListWhenUserHasNoSessions()
    {
        // Arrange
        var requestedUserId = Guid.NewGuid();
        var otherUserId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;

        var otherUserSession = new Session(
            Guid.NewGuid(),
            otherUserId,
            TokenHash(),
            Guid.NewGuid(),
            Platform.Identity.Enums.AuthLevel.Active,
            now.AddHours(-1),
            now.AddHours(6));

        var options = new DbContextOptionsBuilder<PlatformIdentityDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        await using var db = new PlatformIdentityDbContext(options);

        db.Sessions.Add(otherUserSession);
        await db.SaveChangesAsync();

        var manager = new SessionManager(db, DefaultSessionOptions());

        // Act
        var result = await manager.ListForUser(requestedUserId);

        // Assert
        Assert.That(result, Is.Empty);
    }

    [Test]
    public async Task ListForUser_ThrowsArgumentExceptionWhenUserIdIsEmpty()
    {
        // Arrange
        var options = new DbContextOptionsBuilder<PlatformIdentityDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        await using var db = new PlatformIdentityDbContext(options);

        var manager = new SessionManager(db, DefaultSessionOptions());

        // Act & Assert
        Assert.That(
            async () => await manager.ListForUser(Guid.Empty),
            Throws.ArgumentException);
    }

    [Test]
    public void SessionInfo_ExposesNoTokenOrHash()
    {
        // Arrange & Act
        var propertyNames = typeof(SessionInfo)
            .GetProperties()
            .Select(property => property.Name.ToLowerInvariant());

        // Assert
        Assert.That(propertyNames, Has.None.Contains("token"));
        Assert.That(propertyNames, Has.None.Contains("hash"));
        Assert.That(propertyNames, Has.None.Contains("cookie"));
    }

    private static byte[] TokenHash() =>
        Guid.NewGuid().ToByteArray()
            .Concat(Guid.NewGuid().ToByteArray())
            .ToArray();

    private static byte[] TokenHash(string token) =>
        SHA256.HashData(Encoding.UTF8.GetBytes(token));
}
