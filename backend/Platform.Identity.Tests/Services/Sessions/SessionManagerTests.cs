using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using NUnit.Framework;
using System.Security.Cryptography;
using System.Text;
using Platform.Api.Enums.Identity;
using Platform.Identity.Options.Sessions;
using Platform.Api.Services.Identity;
using Platform.Audit.Contracts;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Mfa;
using Platform.Identity.Persistence;
using Platform.Identity.Tests.Helpers;
using Platform.Identity.Models.Sessions;
using Platform.Identity.Services.Audit;
using Platform.Identity.Services.Sessions;

namespace Platform.Identity.Tests.Services.Sessions;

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

        var manager = CreateManager(db);

        Assert.That(await manager.RevokeSession(ownerUserId, revokedHandle), Is.True);
        Assert.That(await manager.RevokeSession(ownerUserId, foreignHandle), Is.False);

        Assert.That(await manager.ValidateAsync(revokedToken), Is.Null);
        Assert.That(await manager.ValidateAsync(otherOwnerToken), Is.Not.Null);
        Assert.That(await manager.ValidateAsync(foreignToken), Is.Not.Null);
    }

    [Test]
    [Category("IDN-03")]
    public async Task RevokeAllForUser_RevokesOnlyActiveSessionsForRequestedUser()
    {
        var userId = Guid.NewGuid();
        var otherUserId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var activeSession = new Session(
            Guid.NewGuid(), userId, TokenHash(), Guid.NewGuid(),
            Platform.Identity.Enums.AuthLevel.Active, now, now.AddHours(8));
        var secondActiveSession = new Session(
            Guid.NewGuid(), userId, TokenHash(), Guid.NewGuid(),
            Platform.Identity.Enums.AuthLevel.Active, now, now.AddHours(8));
        var alreadyRevokedSession = new Session(
            Guid.NewGuid(), userId, TokenHash(), Guid.NewGuid(),
            Platform.Identity.Enums.AuthLevel.Active, now, now.AddHours(8));
        alreadyRevokedSession.Revoke(now);
        var otherUserSession = new Session(
            Guid.NewGuid(), otherUserId, TokenHash(), Guid.NewGuid(),
            Platform.Identity.Enums.AuthLevel.Active, now, now.AddHours(8));

        var options = new DbContextOptionsBuilder<PlatformIdentityDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        await using var db = new PlatformIdentityDbContext(options);
        db.Sessions.AddRange(activeSession, secondActiveSession, alreadyRevokedSession, otherUserSession);
        await db.SaveChangesAsync();

        var manager = CreateManager(db);

        var revokedCount = await manager.RevokeAllForUser(userId, "test");
        var savedSessions = await db.Sessions.AsNoTracking().ToListAsync();

        Assert.That(revokedCount, Is.EqualTo(2));
        Assert.Multiple(() =>
        {
            Assert.That(savedSessions.Single(session => session.Id == activeSession.Id).RevokedAt, Is.Not.Null);
            Assert.That(savedSessions.Single(session => session.Id == secondActiveSession.Id).RevokedAt, Is.Not.Null);
            Assert.That(savedSessions.Single(session => session.Id == alreadyRevokedSession.Id).RevokedAt,
                Is.EqualTo(now));
            Assert.That(savedSessions.Single(session => session.Id == otherUserSession.Id).RevokedAt, Is.Null);
        });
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

        var manager = CreateManager(db);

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
            now.AddMinutes(-10),
            now.AddHours(7));

        // Password accepted, TOTP code not yet: no access from this session. It is well within its own
        // inactivity timeout (US-14), so only the AuthLevel filter can leave it out.
        var mfaPending = new Session(
            Guid.NewGuid(),
            userId,
            TokenHash(),
            Guid.NewGuid(),
            Platform.Identity.Enums.AuthLevel.MfaPending,
            now.AddMinutes(-1),
            now.AddHours(8));

        var options = new DbContextOptionsBuilder<PlatformIdentityDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        await using var db = new PlatformIdentityDbContext(options);

        db.Sessions.AddRange(active, mfaPending);
        await db.SaveChangesAsync();

        var manager = CreateManager(db);

        // Act
        var result = await manager.ListForUser(userId);

        // Assert
        Assert.That(result.Select(session => session.Handle), Is.EqualTo(new[] { active.SessionHandle }));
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

        var manager = CreateManager(db);

        // Act
        var result = await manager.ListForUser(requestedUserId);

        // Assert
        Assert.That(result, Is.Empty);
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

    private static SessionManager CreateManager(
        PlatformIdentityDbContext db,
        TimeProvider? timeProvider = null)
    {
        var policy = new Mock<IMfaPolicy>();
        policy.Setup(value => value.IsRequiredFor(It.IsAny<AccountRole>())).Returns(false);

        var audit = new IdentityAuditProducer(
            Mock.Of<ITrustedAuditWriter>(),
            Mock.Of<ITransactionalAuditWriter>(),
            NullLogger<IdentityAuditProducer>.Instance);

        return new SessionManager(
            db,
            DefaultSessionOptions(),
            policy.Object,
            audit,
            Mock.Of<ICorrelationContext>(),
            timeProvider);
    }
}
