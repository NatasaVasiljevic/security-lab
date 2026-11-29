using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Services;
using Platform.Identity.Tests.Helpers;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Services.Sessions;

namespace Platform.Identity.Tests.Integration.Persistence.Sessions;

/// <summary>
/// IDN-02: <see cref="SessionStore"/> over the real identity.sessions table (PostgreSQL, Testcontainers): a new
/// session stores only the token hash, and a revoke is saved once, never for an expired session, and never over
/// a revoke that another request committed first (<c>RevokedAt</c> is a concurrency token).
/// The class host replaces only the clock, with a Moq mock, so a test can move time.
/// </summary>
[TestFixture]
[NonParallelizable]
[Category("IDN-02")]
public sealed class SessionStoreTests : IntegrationTestBase
{
    private const string Password = "Str0ng-Password!2026";
    private static readonly TimeSpan Lifetime = TimeSpan.FromHours(8);
    private static readonly DateTimeOffset Start = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);

    private readonly Mock<TimeProvider> _clockMock = new() { CallBase = true };
    private WebApplicationFactory<Program> _host = null!;
    private DateTimeOffset _now;

    [OneTimeSetUp]
    public void CreateClockHost()
    {
        _host = Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton(_clockMock.Object);
        }));
    }

    [OneTimeTearDown]
    public async Task DisposeClockHost() => await _host.DisposeAsync();

    [SetUp]
    public void ResetClock() => SetNow(Start);

    [Test]
    public async Task CreateAsync_SameUserTwice_ShouldReturnNewTokens_AndStoreOnlyTheirHashes()
    {
        // Arrange
        var userId = await AddUserAsync();
        using var scope = _host.Services.CreateScope();
        var store = StoreIn(scope);

        // Act
        var (first, firstSession) = await store.CreateAsync(userId, AuthLevel.Active, Lifetime, CancellationToken.None);
        var (second, secondSession) = await store.CreateAsync(userId, AuthLevel.Active, Lifetime, CancellationToken.None);

        // Assert
        Assert.That(first, Is.Not.EqualTo(second));
        var saved = await ReadSavedAsync(firstSession.Id);
        Assert.That(saved.TokenHash, Is.EqualTo(SessionTokenGenerator.Hash(first)));
        Assert.That(saved.TokenHash, Is.Not.EqualTo(System.Text.Encoding.UTF8.GetBytes(first)));
        Assert.That((await ReadSavedAsync(secondSession.Id)).TokenHash, Is.EqualTo(SessionTokenGenerator.Hash(second)));
    }

    [Test]
    public async Task RevokeByTokenAsync_ActiveSession_ShouldReturnTheSession_AndSaveRevokedAt()
    {
        // Arrange
        var (token, session) = await CreateSessionAsync(AuthLevel.Active);

        // Act
        var revoked = await RevokeAsync(token);

        // Assert
        Assert.That(revoked?.Id, Is.EqualTo(session.Id));
        Assert.That((await ReadSavedAsync(session.Id)).RevokedAt, Is.EqualTo(Start));
    }

    [Test]
    public async Task RevokeByTokenAsync_MfaPendingSession_ShouldReturnTheSession_AndSaveRevokedAt()
    {
        // Arrange
        var (token, session) = await CreateSessionAsync(AuthLevel.MfaPending);

        // Act
        var revoked = await RevokeAsync(token);

        // Assert
        Assert.That(revoked?.Id, Is.EqualTo(session.Id));
        Assert.That((await ReadSavedAsync(session.Id)).RevokedAt, Is.EqualTo(Start));
    }

    [Test]
    public async Task RevokeByTokenAsync_SecondCall_ShouldReturnNull_AndKeepTheFirstTime()
    {
        // Arrange
        var (token, session) = await CreateSessionAsync(AuthLevel.Active);
        await RevokeAsync(token);
        Advance(TimeSpan.FromMinutes(1));

        // Act
        var second = await RevokeAsync(token);

        // Assert
        Assert.That(second, Is.Null);
        Assert.That((await ReadSavedAsync(session.Id)).RevokedAt, Is.EqualTo(Start));
    }

    [Test]
    public async Task RevokeByTokenAsync_RevokedByAnotherRequestMeanwhile_ShouldReturnNull_AndKeepTheirTime()
    {
        // Arrange
        // This request's context created the session, so it still tracks the row as not revoked.
        var userId = await AddUserAsync();
        using var scope = _host.Services.CreateScope();
        var store = StoreIn(scope);
        var (token, session) = await store.CreateAsync(userId, AuthLevel.Active, Lifetime, CancellationToken.None);
        // Then another request, with its own context, revokes it first and commits.
        await RevokeAsync(token);
        Advance(TimeSpan.FromMinutes(1));

        // Act
        var revoked = await store.RevokeByTokenAsync(token, CancellationToken.None);

        // Assert
        Assert.That(revoked, Is.Null);
        Assert.That((await ReadSavedAsync(session.Id)).RevokedAt, Is.EqualTo(Start));
    }

    [Test]
    public async Task RevokeByTokenAsync_ExpiredSession_ShouldReturnNull_AndChangeNothing()
    {
        // Arrange
        var (token, session) = await CreateSessionAsync(AuthLevel.Active);
        Advance(Lifetime);

        // Act
        var revoked = await RevokeAsync(token);

        // Assert
        Assert.That(revoked, Is.Null);
        Assert.That((await ReadSavedAsync(session.Id)).RevokedAt, Is.Null);
    }

    [TestCase("unknown-token")]
    [TestCase("")]
    [TestCase("   ")]
    public async Task RevokeByTokenAsync_UnknownOrBlankToken_ShouldReturnNull(string token)
    {
        // Act
        var revoked = await RevokeAsync(token);

        // Assert
        Assert.That(revoked, Is.Null);
    }

    [Test]
    public async Task RevokeByTokenAsync_UserWithTwoSessions_ShouldLeaveTheOtherSessionValid()
    {
        // Arrange
        var userId = await AddUserAsync();
        var (token, _) = await CreateSessionAsync(userId, AuthLevel.Active);
        var (_, other) = await CreateSessionAsync(userId, AuthLevel.Active);

        // Act
        await RevokeAsync(token);

        // Assert
        Assert.That((await ReadSavedAsync(other.Id)).RevokedAt, Is.Null);
    }

    private void SetNow(DateTimeOffset now)
    {
        _now = now;
        _clockMock.Setup(t => t.GetUtcNow()).Returns(now);
    }

    private void Advance(TimeSpan by) => SetNow(_now + by);

    private static ISessionStore StoreIn(IServiceScope scope) =>
        scope.ServiceProvider.GetRequiredService<ISessionStore>();

    // identity.sessions has a foreign key to identity.accounts, so every session needs an existing account.
    private static async Task<Guid> AddUserAsync() =>
        (await UserTestData.AddAsync(Factory, $"{Guid.NewGuid():N}@example.com", Password)).Id;

    private async Task<(string RawToken, Session Session)> CreateSessionAsync(AuthLevel level) =>
        await CreateSessionAsync(await AddUserAsync(), level);

    // Each call is its own request: a new scope, so a new DbContext.
    private async Task<(string RawToken, Session Session)> CreateSessionAsync(Guid userId, AuthLevel level)
    {
        using var scope = _host.Services.CreateScope();
        return await StoreIn(scope).CreateAsync(userId, level, Lifetime, CancellationToken.None);
    }

    private async Task<Session?> RevokeAsync(string token)
    {
        using var scope = _host.Services.CreateScope();
        return await StoreIn(scope).RevokeByTokenAsync(token, CancellationToken.None);
    }

    // Reads through a new context, so the test sees what was saved and not a tracked object.
    private static async Task<Session> ReadSavedAsync(Guid id) =>
        await SessionTestData.GetAsync(Factory, id)
        ?? throw new InvalidOperationException($"Session {id} is missing.");
}
