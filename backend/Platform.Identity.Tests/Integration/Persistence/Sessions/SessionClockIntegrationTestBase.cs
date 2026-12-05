using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Models.Sessions;
using Platform.Identity.Tests.Helpers;

namespace Platform.Identity.Tests.Integration.Persistence.Sessions;

/// <summary>
/// Shared setup of the <c>SessionManager</c> integration tests: the real host on the shared PostgreSQL, with only the
/// clock replaced by a Moq mock, so a test can move time. Every <see cref="InRequestAsync{TResult}"/> call is its own
/// request (a new scope, so a new DbContext), and what a test reads back is what was saved, not a tracked object.
/// </summary>
public abstract class SessionClockIntegrationTestBase : IntegrationTestBase
{
    protected static readonly DateTimeOffset Start = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);

    private const string Password = "Str0ng-Password!2026";

    private readonly Mock<TimeProvider> _clockMock = new() { CallBase = true };

    /// <summary>The host whose clock is the mock. <see cref="IntegrationTestBase.Factory"/> keeps the real one.</summary>
    protected WebApplicationFactory<Program> Host { get; private set; } = null!;

    /// <summary>The time the mocked clock currently returns.</summary>
    protected DateTimeOffset Now { get; private set; }

    [OneTimeSetUp]
    public void CreateClockHost() => Host = HostWithClock(_clockMock.Object);

    [OneTimeTearDown]
    public async Task DisposeClockHost() => await Host.DisposeAsync();

    [SetUp]
    public void ResetClock() => SetNow(Start);

    protected void SetNow(DateTimeOffset now)
    {
        Now = now;
        _clockMock.Setup(t => t.GetUtcNow()).Returns(now);
    }

    protected void Advance(TimeSpan by) => SetNow(Now + by);

    protected async Task<TResult> InRequestAsync<TResult>(Func<ISessionManager, Task<TResult>> action)
    {
        await using var scope = Host.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<ISessionManager>());
    }

    protected Task<ValidateSession?> ValidateAsync(string token) =>
        InRequestAsync(manager => manager.ValidateAsync(token));

    // identity.sessions has a foreign key to identity.accounts, and ValidateAsync refuses a session whose account is
    // missing or not Active (IDN-03 / SEC-03), so every session belongs to a persisted Active account.
    protected static async Task<Guid> AddUserAsync() =>
        (await UserTestData.AddAsync(Factory, $"{Guid.NewGuid():N}@example.com", Password)).Id;

    protected Task<(string RawToken, Session Session)> CreateSessionAsync(
        Guid userId, AuthLevel level = AuthLevel.Active, TimeSpan? lifetime = null) =>
        SessionTestData.CreateAsync(Host, userId, level, lifetime);

    protected async Task<Session> ReadSavedAsync(Guid id) =>
        await SessionTestData.GetAsync(Host, id)
        ?? throw new InvalidOperationException($"Session {id} is missing.");
}
