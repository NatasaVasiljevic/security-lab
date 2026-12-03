using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Platform.AssignmentOverview.Infrastructure;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Models.Sessions;
using Platform.Identity.Services.Sessions;

namespace Platform.MyAssignments.Tests;

// ASN-02, OPS-08: odbijen zahtev ostavlja trag u logu sa istim correlationId kao X-Correlation-ID,
// a u logu nema tajni (sesijskog tokena).
[TestFixture]
public class MyAssignmentsDeniedRequestLogTests
{
    private const string Route = "/api/me/assignments";
    private const string ValidToken = "valid-session-token-for-log-test";
    private const string UnknownToken = "tajni-nepoznat-token-9f8e7d6c5b4a";

    private static (WebApplicationFactory<Program> Factory, CapturingLoggerProvider Logs) CreateHost(string environment)
    {
        var logs = new CapturingLoggerProvider();
        var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(environment);
            builder.ConfigureLogging(logging =>
            {
                logging.AddProvider(logs);
                logging.AddFilter<CapturingLoggerProvider>(null, LogLevel.Information);
            });
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<ISessionManager>();
                services.AddSingleton<ISessionManager>(
                    new FixedSession(ValidToken, Guid.Parse(DevelopmentAssignmentData.StudentId)));
            });
        });
        return (factory, logs);
    }

    private static HttpRequestMessage Get(string? token)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, Route);
        if (token is not null)
            request.Headers.Add("Cookie", $"{SessionCookie.Name}={token}");
        return request;
    }

    [Test]
    public async Task RequestWithoutSession_IsLoggedWithResponseCorrelationId()
    {
        var (factory, logs) = CreateHost("Development");
        using var _ = factory;
        using var client = factory.CreateClient();

        var response = await client.SendAsync(Get(token: null));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        var correlationId = response.Headers.GetValues("X-Correlation-ID").Single();
        Assert.That(logs.Messages, Has.Some.Contains(correlationId));
    }

    [Test]
    public async Task RequestWithUnknownSession_IsLogged_WithoutTheToken()
    {
        var (factory, logs) = CreateHost("Development");
        using var _ = factory;
        using var client = factory.CreateClient();

        var response = await client.SendAsync(Get(UnknownToken));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        var correlationId = response.Headers.GetValues("X-Correlation-ID").Single();
        Assert.That(logs.Messages, Has.Some.Contains(correlationId));
        Assert.That(logs.Messages, Has.None.Contains(UnknownToken));
    }

    [Test]
    public async Task UnavailableService_IsLoggedWithSameCorrelationId_DetailOnlyInLog()
    {
        var (factory, logs) = CreateHost("Production");
        using var _ = factory;
        using var client = factory.CreateClient();

        var response = await client.SendAsync(Get(ValidToken));
        var body = await response.Content.ReadAsStringAsync();

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
        var correlationId = response.Headers.GetValues("X-Correlation-ID").Single();
        using (var json = JsonDocument.Parse(body))
        {
            Assert.That(json.RootElement.GetProperty("correlationId").GetString(), Is.EqualTo(correlationId));
        }

        // Koji ugovor nije povezan vidi se samo u logu, nikad u odgovoru klijentu.
        Assert.That(logs.Messages, Has.Some.Contains(correlationId).And.Contains("not connected"));
        Assert.That(body, Does.Not.Contain("IStudentCourseReader"));
        Assert.That(logs.Messages, Has.None.Contains(ValidToken));
    }

    private sealed class FixedSession(string token, Guid userId) : ISessionManager
    {
        public Task<ValidateSession?> ValidateAsync(string value, CancellationToken ct = default)
            => Task.FromResult<ValidateSession?>(
                value == token ? new ValidateSession(Guid.NewGuid(), userId, AuthLevel.Active) : null);

        public Task<int> RevokeAllForUser(Guid id, string reason, CancellationToken ct = default) => Task.FromResult(0);

        public Task<bool> RevokeSession(Guid ownerUserId, Guid sessionHandle, CancellationToken ct = default)
            => Task.FromResult(false);

        public Task<IReadOnlyList<SessionInfo>> ListForUser(Guid id, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<SessionInfo>>(Array.Empty<SessionInfo>());
    }

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        private readonly ConcurrentQueue<string> _messages = new();

        public IReadOnlyList<string> Messages => _messages.ToArray();

        public ILogger CreateLogger(string categoryName) => new Logger(_messages);

        public void Dispose()
        {
        }

        private sealed class Logger(ConcurrentQueue<string> messages) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter) =>
                messages.Enqueue(formatter(state, exception));
        }
    }
}
