using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Platform.Identity.Options.Sessions;
using Platform.Api.Services.Identity;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Enums.Sessions;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Services.Sessions;

namespace Platform.Identity.Tests.Services.Sessions;

[TestFixture]
public class StoreSessionCreatorTests
{
    private const string Token = "opaque-session-token-value";

    private FakeStore _store = null!;
    private StoreSessionCreator _creator = null!;
    private IOptions<SessionOptions> _options = null!;

    [SetUp]
    public void SetUp()
    {
        _store = new FakeStore();
        _options = Microsoft.Extensions.Options.Options.Create(new SessionOptions
        {
            AbsoluteLifetimeMinutes = 60,
            ActivityTimeoutMinutes = 45,
            MfaPendingTimeoutMinutes = 5
        });
        _creator = new StoreSessionCreator(_store, _options, NullLogger<StoreSessionCreator>.Instance);
    }

    [Test]
    public async Task Create_ReturnsTokenHandleAndExpiryFromTheStore()
    {
        var userId = Guid.NewGuid();

        var issued = (await _creator.CreateAsync(userId, AuthLevel.Active)).Session;

        Assert.That(issued!.Token, Is.EqualTo(Token));
        Assert.That(issued.Handle, Is.EqualTo(_store.Created!.SessionHandle));
        Assert.That(issued.ExpiresAt, Is.EqualTo(_store.Created.ExpiresAt));
        Assert.That(_store.Created.UserId, Is.EqualTo(userId));
        Assert.That(_store.LastLifetime, Is.EqualTo(TimeSpan.FromMinutes(_options.Value.AbsoluteLifetimeMinutes)));
    }

    [TestCase(AuthLevel.Active)]
    [TestCase(AuthLevel.MfaPending)]
    public async Task Create_KeepsTheAuthLevel(AuthLevel level)
    {
        await _creator.CreateAsync(Guid.NewGuid(), level);

        Assert.That(_store.Created!.AuthLevel, Is.EqualTo(level));
        Assert.That(
            _store.LastLifetime,
            Is.EqualTo(TimeSpan.FromMinutes(
                level == AuthLevel.Active
                    ? _options.Value.AbsoluteLifetimeMinutes
                    : _options.Value.MfaPendingTimeoutMinutes)));
    }

    [Test]
    public async Task Create_UndefinedLevel_ReturnsUnavailable_AndStoresNoSession()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var store = new Mock<ISessionStore>(MockBehavior.Strict);
        var logger = new Mock<ILogger<StoreSessionCreator>>();
        var creator = new StoreSessionCreator(store.Object, _options, logger.Object);

        // Act
        var result = await creator.CreateAsync(userId, (AuthLevel)99);

        // Assert
        Assert.That(result.Outcome, Is.EqualTo(SessionCreationOutcome.Unavailable));
        Assert.That(result.Session, Is.Null);
        store.VerifyNoOtherCalls();
        logger.Verify(l => l.Log(
            LogLevel.Error,
            It.IsAny<EventId>(),
            It.Is<It.IsAnyType>((state, _) => state != null && state.ToString()!.Contains("99")
                && !state.ToString()!.Contains(userId.ToString())),
            null,
            It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.Once);
    }

    [Test]
    public async Task Create_DatabaseFailure_ReturnsUnavailable()
    {
        _store.Failure = new DbUpdateException("database is down");

        var result = await _creator.CreateAsync(Guid.NewGuid(), AuthLevel.Active);

        Assert.That(result.Outcome, Is.EqualTo(SessionCreationOutcome.Unavailable));
        Assert.That(result.Session, Is.Null);
    }

    [Test]
    public async Task Create_AccountNoLongerActive_ReturnsAccountNotActive_AndStoresNoSession()
    {
        _store.AccountIsActive = false;

        var result = await _creator.CreateAsync(Guid.NewGuid(), AuthLevel.Active);

        Assert.That(result.Outcome, Is.EqualTo(SessionCreationOutcome.AccountNotActive));
        Assert.That(result.Session, Is.Null);
        Assert.That(_store.Created, Is.Null);
    }

    private sealed class FakeStore : ISessionStore
    {
        public Exception? Failure { get; set; }
        public bool AccountIsActive { get; set; } = true;
        public Session? Created { get; private set; }
        public TimeSpan? LastLifetime { get; private set; }

        public Task<(string RawToken, Session Session)> CreateAsync(
            Guid userId, AuthLevel level, TimeSpan lifetime, CancellationToken ct) => throw new NotSupportedException();

        public Task<(string RawToken, Session Session)?> CreateForActiveAccountAsync(
            Guid userId, AuthLevel level, TimeSpan lifetime, CancellationToken ct)
        {
            if (Failure is not null) throw Failure;
            if (!AccountIsActive) return Task.FromResult<(string RawToken, Session Session)?>(null);

            var now = DateTimeOffset.UtcNow;
            LastLifetime = lifetime;
            Created = new Session(Guid.NewGuid(), userId, new byte[32], Guid.NewGuid(), level, now, now + lifetime);
            return Task.FromResult<(string RawToken, Session Session)?>((Token, Created));
        }

        public Task<Session?> FindByTokenAsync(string rawToken, CancellationToken ct) => throw new NotSupportedException();
        public Task<Session?> RevokeByTokenAsync(string rawToken, CancellationToken ct) => throw new NotSupportedException();
        public Task TouchAsync(Session session, DateTimeOffset now, CancellationToken ct) => throw new NotSupportedException();
    }
}
