using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Platform.Identity.Options.Sessions;
using Platform.Api.Services.Identity;
using Platform.Audit.Contracts;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Mfa;
using Platform.Identity.Persistence;
using Platform.Identity.Persistence.Sessions;
using Platform.Identity.Tests.Helpers;
using Platform.Identity.Models.Sessions;
using Platform.Identity.Services.Audit;
using Platform.Identity.Services.Sessions;

namespace Platform.Identity.Tests.Services.Sessions;

/// IDN-07: ValidateAsync runs on every protected request and reads the saved state of the session.
[TestFixture]
[Category("IDN-07")]
public class SessionManagerValidationTests
{
    private TimeSpan _lifetime = TimeSpan.FromHours(8);

    private DbContextOptions<PlatformIdentityDbContext> _options = null!;
    private MovableClock _clock = null!;
    private PlatformIdentityDbContext _db = null!;
    private SessionManager _manager = null!;

    private IOptions<SessionOptions> _optionsTime = null!;
    [SetUp]
    public void SetUp()
    {
        _options = new DbContextOptionsBuilder<PlatformIdentityDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        _optionsTime = SessionOptionsTestDefaults.Create();
        _clock = new MovableClock();
        _db = new PlatformIdentityDbContext(_options);
        _manager = CreateManager(_db, _optionsTime, _clock);
        _lifetime = TimeSpan.FromMinutes(_optionsTime.Value.AbsoluteLifetimeMinutes);
    }

    [TearDown]
    public void TearDown() => _db.Dispose();

    [Test]
    public async Task ActiveSession_IsValid_AndLastActivityIsUpdated()
    {
        var userId = Guid.NewGuid();
        var (token, session) = await CreateSessionAsync(userId);
        _clock.Advance(TimeSpan.FromMinutes(5));

        var result = await _manager.ValidateAsync(token);

        Assert.That(result, Is.EqualTo(new ValidateSession(session.SessionHandle, userId, AuthLevel.Active)));
        Assert.That(ReadSaved(session.Id).LastActivityAt, Is.EqualTo(_clock.GetUtcNow()));
    }

    [Test]
    public async Task MfaPendingSession_IsReturnedWithItsLevel_SoThePolicyCanRefuseIt()
    {
        var (token, _) = await CreateSessionAsync(Guid.NewGuid(), AuthLevel.MfaPending);

        var result = await _manager.ValidateAsync(token);

        Assert.That(result!.Level, Is.EqualTo(AuthLevel.MfaPending));
    }

    [Test]
    public async Task RevokedSession_IsRejected_AndLastActivityIsNotUpdated()
    {
        var (token, session) = await CreateSessionAsync(Guid.NewGuid());
        await RevokeAsync(token);
        var activityBefore = ReadSaved(session.Id).LastActivityAt;
        _clock.Advance(TimeSpan.FromMinutes(5));

        var result = await _manager.ValidateAsync(token);

        Assert.That(result, Is.Null);
        Assert.That(ReadSaved(session.Id).LastActivityAt, Is.EqualTo(activityBefore));
    }

    [Test]
    public async Task SessionRevokedAfterItWasUsed_IsRejectedOnTheNextRequest()
    {
        // Same token, another tab or a copy of the token: the check always reads the saved state.
        var (token, _) = await CreateSessionAsync(Guid.NewGuid());
        Assert.That(await _manager.ValidateAsync(token), Is.Not.Null);

        await RevokeAsync(token);

        using var nextRequestDb = new PlatformIdentityDbContext(_options);
        Assert.That(await CreateManager(nextRequestDb, _optionsTime, _clock).ValidateAsync(token), Is.Null);
    }

    [Test]
    public async Task ExpiredSession_IsRejected_AtTheExactExpiryTime()
    {
        var (token, _) = await CreateSessionAsync(Guid.NewGuid());
        for (var elapsed = 0; elapsed + 44 < 480; elapsed += 44)
        {
            _clock.Advance(TimeSpan.FromMinutes(44));
            Assert.That(await _manager.ValidateAsync(token), Is.Not.Null);
        }
        _clock.Advance(TimeSpan.FromMinutes(40));
        Assert.That(await _manager.ValidateAsync(token), Is.Null);
    }

    [Test]
    public async Task SessionJustBeforeExpiry_IsStillValid()
    {
        var (token, _) = await CreateSessionAsync(Guid.NewGuid());
        for (var i = 0; i < 10; i++)
        {
            _clock.Advance(TimeSpan.FromMinutes(44));
            Assert.That(await _manager.ValidateAsync(token), Is.Not.Null);
        }
        _clock.Advance(_lifetime - TimeSpan.FromMinutes(440) - TimeSpan.FromSeconds(1));

        Assert.That(await _manager.ValidateAsync(token), Is.Not.Null);
    }

    [Test]
    public async Task ListForUser_DropsASession_AtTheExactExpiryTime()
    {
        var userId = Guid.NewGuid();
        var (_, session) = await CreateSessionAsync(userId);
        var optionsWithoutEarlierInactivityExpiry = Microsoft.Extensions.Options.Options.Create(new SessionOptions
        {
            AbsoluteLifetimeMinutes = _optionsTime.Value.AbsoluteLifetimeMinutes,
            ActivityTimeoutMinutes = (int)_lifetime.TotalMinutes + 1,
            MfaPendingTimeoutMinutes = _optionsTime.Value.MfaPendingTimeoutMinutes
        });
        var manager = CreateManager(_db, optionsWithoutEarlierInactivityExpiry, _clock);

        _clock.Advance(_lifetime - TimeSpan.FromSeconds(1));
        Assert.That((await manager.ListForUser(userId)).Select(info => info.Handle),
            Is.EqualTo(new[] { session.SessionHandle }));

        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.That(await manager.ListForUser(userId), Is.Empty);
    }

    [Test]
    public async Task RevokeSession_AndRevokeAllForUser_StampTheRevocationFromTheClock()
    {
        var userId = Guid.NewGuid();
        var (_, first) = await CreateSessionAsync(userId);
        var (_, second) = await CreateSessionAsync(userId);
        _clock.Advance(TimeSpan.FromMinutes(10));

        Assert.That(await _manager.RevokeSession(userId, first.SessionHandle), Is.True);
        Assert.That(ReadSaved(first.Id).RevokedAt, Is.EqualTo(_clock.GetUtcNow()));

        _clock.Advance(TimeSpan.FromMinutes(5));
        Assert.That(await _manager.RevokeAllForUser(userId, "test"), Is.EqualTo(1));
        Assert.That(ReadSaved(second.Id).RevokedAt, Is.EqualTo(_clock.GetUtcNow()));
    }

    [Test]
    public async Task RevokingOneSession_LeavesOtherSessionsOfTheUserValid()
    {
        var userId = Guid.NewGuid();
        var (revokedToken, _) = await CreateSessionAsync(userId);
        var (otherToken, _) = await CreateSessionAsync(userId);

        await RevokeAsync(revokedToken);

        Assert.That(await _manager.ValidateAsync(revokedToken), Is.Null);
        Assert.That(await _manager.ValidateAsync(otherToken), Is.Not.Null);
    }

    [TestCase("unknown-token")]
    [TestCase("")]
    [TestCase("   ")]
    [TestCase("' OR '1'='1")]
    [TestCase("'; DROP TABLE sessions; --")]
    [TestCase("\0")]
    [TestCase("šđčćž-токен-🔒")]
    public async Task UnknownBlankOrMaliciousToken_IsRejected(string token)
    {
        await CreateSessionAsync(Guid.NewGuid());

        Assert.That(await _manager.ValidateAsync(token), Is.Null);
    }

    [Test]
    public async Task VeryLongToken_IsRejected()
    {
        await CreateSessionAsync(Guid.NewGuid());

        Assert.That(await _manager.ValidateAsync(new string('a', 100_000)), Is.Null);
    }

    [Test]
    public async Task TokenWithChangedCaseOrExtraCharacter_IsRejected()
    {
        var (token, _) = await CreateSessionAsync(Guid.NewGuid());

        Assert.That(await _manager.ValidateAsync(token.ToUpperInvariant()), Is.Null);
        Assert.That(await _manager.ValidateAsync(token + "x"), Is.Null);
        Assert.That(await _manager.ValidateAsync(token[..^1]), Is.Null);
    }

    // US-14: an MfaPending session has its own, shorter inactivity timeout (5 minutes by default).

    [Test]
    [Category("US-14")]
    public async Task ValidateAsync_MfaPendingSessionJustBeforeItsTimeout_IsValid()
    {
        // Arrange
        var (token, _) = await CreateSessionAsync(Guid.NewGuid(), AuthLevel.MfaPending);
        _clock.Advance(TimeSpan.FromMinutes(_optionsTime.Value.MfaPendingTimeoutMinutes) - TimeSpan.FromSeconds(1));

        // Act
        var validated = await _manager.ValidateAsync(token);

        // Assert
        Assert.That(validated, Is.Not.Null);
    }

    [Test]
    [Category("US-14")]
    public async Task ValidateAsync_MfaPendingSessionAtExactlyItsTimeout_IsRejected()
    {
        // Arrange
        var (token, _) = await CreateSessionAsync(Guid.NewGuid(), AuthLevel.MfaPending);
        _clock.Advance(TimeSpan.FromMinutes(_optionsTime.Value.MfaPendingTimeoutMinutes));

        // Act
        var validated = await _manager.ValidateAsync(token);

        // Assert
        Assert.That(validated, Is.Null);
    }

    [Test]
    [Category("US-14")]
    public async Task ValidateAsync_MfaPendingSessionPastItsTimeout_IsRejected()
    {
        // Arrange
        var (token, _) = await CreateSessionAsync(Guid.NewGuid(), AuthLevel.MfaPending);
        _clock.Advance(TimeSpan.FromMinutes(_optionsTime.Value.MfaPendingTimeoutMinutes + 1));

        // Act
        var validated = await _manager.ValidateAsync(token);

        // Assert
        Assert.That(validated, Is.Null);
    }

    [Test]
    [Category("US-14")]
    public async Task ValidateAsync_ActiveSessionPastItsActivityTimeout_IsRejected_AndRevoked()
    {
        // Arrange
        // A request after one minute moves LastActivityAt, so the timeout counts from that request.
        var (token, session) = await CreateSessionAsync(Guid.NewGuid());
        _clock.Advance(TimeSpan.FromMinutes(1));
        Assert.That(await _manager.ValidateAsync(token), Is.Not.Null);
        _clock.Advance(TimeSpan.FromMinutes(_optionsTime.Value.ActivityTimeoutMinutes));

        // Act
        var validated = await _manager.ValidateAsync(token);

        // Assert
        Assert.That(validated, Is.Null);
        Assert.That(ReadSaved(session.Id).RevokedAt, Is.EqualTo(_clock.GetUtcNow()));
    }

    // Sessions are created and revoked through their own contexts, like separate requests would do.
    private async Task<(string Token, Session Session)> CreateSessionAsync(Guid userId, AuthLevel level = AuthLevel.Active)
    {
        using var db = new PlatformIdentityDbContext(_options);

        // IDN-03 / SEC-03: ValidateAsync refuses a session whose account is missing or not Active,
        // so every session here belongs to a persisted Active account.
        if (!await db.Accounts.AnyAsync(account => account.Id == userId))
        {
            db.Accounts.Add(new UserAccount(userId, $"{userId:N}@example.test"));
            await db.SaveChangesAsync();
        }

        return await new SessionStore(db, _clock).CreateAsync(userId, level, _lifetime, CancellationToken.None);
    }

    private async Task RevokeAsync(string token)
    {
        using var db = new PlatformIdentityDbContext(_options);
        await new SessionStore(db, _clock).RevokeByTokenAsync(token, CancellationToken.None);
    }

    private Session ReadSaved(Guid id)
    {
        using var fresh = new PlatformIdentityDbContext(_options);
        return fresh.Sessions.AsNoTracking().Single(s => s.Id == id);
    }

    private static SessionManager CreateManager(
        PlatformIdentityDbContext db,
        IOptions<SessionOptions> options,
        TimeProvider clock)
    {
        var policy = new Mock<IMfaPolicy>();
        policy.Setup(value => value.IsRequiredFor(It.IsAny<AccountRole>())).Returns(false);

        var audit = new IdentityAuditProducer(
            Mock.Of<ITrustedAuditWriter>(),
            Mock.Of<ITransactionalAuditWriter>(),
            NullLogger<IdentityAuditProducer>.Instance);

        return new SessionManager(
            db,
            options,
            policy.Object,
            audit,
            Mock.Of<ICorrelationContext>(),
            clock);
    }

    private sealed class MovableClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan by) => _now += by;
    }
}
