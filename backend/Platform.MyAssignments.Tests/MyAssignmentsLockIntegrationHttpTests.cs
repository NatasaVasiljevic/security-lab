using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Npgsql;
using Platform.AssignmentOverview.Infrastructure;
using Platform.AssignmentPrerequisites.Composition;
using Platform.AssignmentPrerequisites.Contracts;
using Platform.AssignmentPrerequisites.Domain;
using Platform.AssignmentPrerequisites.Infrastructure.Persistence;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Models.Sessions;
using Platform.Identity.Services.Sessions;
using Testcontainers.PostgreSql;

namespace Platform.MyAssignments.Tests;

// ASN-02 + ASN-07 TIM 16 (Dimitrije Pešić), celina 5: GET /api/me/assignments preko pravog HTTP pipeline-a
// (korelacija, sesija, centralni Access, endpoint, MyAssignmentsService, AssignmentLockService) sa PRAVIM
// PostgreSQL skladištem preduslova, registrovanim Jovanovim AddAssignmentPrerequisites(connectionString).
// Zamenjeni su samo: sesija (FixedSession, isti obrazac kao MyAssignmentsWithDataTests) i, u jednom testu,
// čitač ishoda koji pukne. Ostali izvori su razvojni (Development), kao u ostalim testovima ovog projekta.
// Testni host sam registruje PostgreSQL skladište (jednokratni Testcontainers kontejner), nezavisno od
// podešavanja AssignmentPrerequisites:UseDatabase. Pravi API od #564 bira PostgreSQL samo u Developmentu
// uz UseDatabase=true (inače memorija); taj izbor pri pokretanju proverava MyAssignmentsPrerequisiteDatabaseTests.
[TestFixture]
[Category("Integration")]
[NonParallelizable]
public sealed class MyAssignmentsLockIntegrationHttpTests
{
    private const string Route = "/api/me/assignments";
    private const string Token = "m5-session-token";
    private const string TeacherId = "44444444-4444-4444-4444-444444444444";

    // Preduslov zaključane dodele koji student ne vidi (nije u njegovoj ASN-02 listi). Ne sme da se pojavi u odgovoru.
    private static readonly Guid HiddenPrerequisiteId = Guid.Parse("e7000000-0000-0000-0000-0000000000e7");

    private readonly PostgreSqlContainer _database = new PostgreSqlBuilder("postgres:17-alpine")
        .WithDatabase("asn07_http")
        .WithUsername("asn07_test")
        .Build();

    private string _connectionString = null!;

    [OneTimeSetUp]
    public async Task StartDatabaseAndSeed()
    {
        await _database.StartAsync();
        _connectionString = _database.GetConnectionString();

        var options = new DbContextOptionsBuilder<AssignmentPrerequisitesDbContext>();
        options.UseAssignmentPrerequisitesNpgsql(_connectionString);
        await using var db = new AssignmentPrerequisitesDbContext(options.Options);
        await db.Database.MigrateAsync();

        // Isti preduslovi kao razvojni podaci, ali sada u pravoj bazi, plus jedan skriveni preduslov.
        var store = new PostgresAssignmentPrerequisiteStore(db);
        foreach (AssignmentPrerequisite prerequisite in DevelopmentLockData.CreatePrerequisites())
        {
            Assert.That(await store.AddAsync(prerequisite), Is.EqualTo(AddPrerequisiteOutcome.Added));
        }

        PrerequisiteResult hidden = AssignmentPrerequisite.Create(
            DevelopmentAssignmentData.CourseOib,
            DevelopmentLockData.LockedAssignmentId,
            HiddenPrerequisiteId,
            CompletionRequirement.Passed,
            TeacherId,
            DateTimeOffset.UtcNow);
        Assert.That(hidden.IsSuccess, Is.True);
        Assert.That(await store.AddAsync(hidden.Value!), Is.EqualTo(AddPrerequisiteOutcome.Added));
    }

    [OneTimeTearDown]
    public async Task StopDatabase() => await _database.DisposeAsync();

    // Pozitivna kontrola: prava baza preduslova, zaključanost se računa na serveru, a skriveni preduslov se ne navodi.
    [Test]
    public async Task RealPrerequisiteStore_LockedAssignmentIsLocked_AndHiddenPrerequisiteIsNotListed()
    {
        var (factory, _) = CreateHost(_connectionString);
        using var _f = factory;
        using var client = factory.CreateClient();

        var response = await client.SendAsync(Get(Token));
        var body = await response.Content.ReadAsStringAsync();

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), body);
        using var json = JsonDocument.Parse(body);
        var items = json.RootElement.GetProperty("assignments").EnumerateArray()
            .ToDictionary(a => a.GetProperty("assignmentId").GetGuid());

        var locked = items[DevelopmentLockData.LockedAssignmentId];
        Assert.Multiple(() =>
        {
            Assert.That(locked.GetProperty("isLocked").GetBoolean(), Is.True);
            Assert.That(locked.GetProperty("availability").GetString(), Is.EqualTo("locked"));
            Assert.That(
                locked.GetProperty("missingAssignmentIds").EnumerateArray().Select(x => x.GetGuid()),
                Is.EquivalentTo(new[] { DevelopmentAssignmentData.OibAssignmentId }));
            Assert.That(items[DevelopmentLockData.UnlockedAssignmentId].GetProperty("isLocked").GetBoolean(), Is.False);
            Assert.That(body, Does.Not.Contain(HiddenPrerequisiteId.ToString()));
        });
    }

    // P4 na HTTP nivou: baza preduslova nije dostupna. Kontrolisan 503 bez liste, bez detalja greške i bez ID-jeva;
    // u logu je ugovor i isti correlationId kao u odgovoru.
    [Test]
    public async Task PrerequisiteDatabaseUnreachable_Returns503_WithoutDataOrErrorDetails()
    {
        var (factory, logs) = CreateHost(UnreachableConnectionString());
        using var _f = factory;
        using var client = factory.CreateClient();

        var response = await client.SendAsync(Get(Token));

        var correlationId = await AssertServiceUnavailableAsync(response);
        Assert.That(
            logs.Messages.Any(m => m.Contains(nameof(IAssignmentPrerequisiteStore)) && m.Contains(correlationId)),
            Is.True,
            "log sadrži ugovor i correlationId");
    }

    // P4 na HTTP nivou: baza preduslova radi, ali izvor ishoda (ATT/EVAL) pukne. Nijedna dodela se ne prikazuje
    // kao otključana; odgovor je 503.
    [Test]
    public async Task OutcomeReaderThrows_Returns503_WithoutDataOrErrorDetails()
    {
        var (factory, logs) = CreateHost(
            _connectionString,
            services =>
            {
                services.RemoveAll<IAttemptOutcomeReader>();
                services.AddSingleton<IAttemptOutcomeReader, ThrowingOutcomeReader>();
            });
        using var _f = factory;
        using var client = factory.CreateClient();

        var response = await client.SendAsync(Get(Token));

        var correlationId = await AssertServiceUnavailableAsync(response);
        Assert.That(
            logs.Messages.Any(m => m.Contains(nameof(IAttemptOutcomeReader)) && m.Contains(correlationId)),
            Is.True,
            "log sadrži ugovor i correlationId");
    }

    // Redosled: bez sesije je 401 i pre nego što se dođe do baze preduslova (i kad je baza nedostupna).
    [Test]
    public async Task WithoutSession_Returns401_EvenWhenPrerequisiteDatabaseIsUnreachable()
    {
        var (factory, logs) = CreateHost(UnreachableConnectionString());
        using var _f = factory;
        using var client = factory.CreateClient();

        var response = await client.SendAsync(Get(token: null));
        var body = await response.Content.ReadAsStringAsync();

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(body, Does.Not.Contain("assignments\""));
            Assert.That(logs.Messages, Has.None.Contains(nameof(IAssignmentPrerequisiteStore)));
        });
    }

    private static (WebApplicationFactory<Program> Factory, CapturingLoggerProvider Logs) CreateHost(
        string prerequisiteConnectionString,
        Action<IServiceCollection>? configure = null)
    {
        var logs = new CapturingLoggerProvider();
        var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.ConfigureLogging(logging =>
            {
                logging.AddProvider(logs);
                logging.AddFilter<CapturingLoggerProvider>(null, LogLevel.Information);
            });
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<ISessionManager>();
                services.AddSingleton<ISessionManager>(
                    new FixedSession(Token, Guid.Parse(DevelopmentAssignmentData.StudentId)));

                // Razvojno skladište u memoriji se menja pravim PostgreSQL skladištem (Jovanova registracija).
                services.RemoveAll<IAssignmentPrerequisiteStore>();
                Assert.That(
                    services.AddAssignmentPrerequisites(prerequisiteConnectionString),
                    Is.EqualTo(AssignmentPrerequisitesRegistration.Registered));

                configure?.Invoke(services);
            });
        });
        return (factory, logs);
    }

    private static HttpRequestMessage Get(string? token)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, Route);
        if (token is not null)
        {
            request.Headers.Add("Cookie", $"{SessionCookie.Name}={token}");
        }

        return request;
    }

    private static async Task<string> AssertServiceUnavailableAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable), body);

        using var json = JsonDocument.Parse(body);
        var correlationId = json.RootElement.GetProperty("correlationId").GetString();
        var headerCorrelationId = response.Headers.GetValues("X-Correlation-ID").Single();

        Assert.Multiple(() =>
        {
            Assert.That(json.RootElement.GetProperty("error").GetString(), Is.EqualTo("service_unavailable"));
            Assert.That(correlationId, Is.EqualTo(headerCorrelationId));
            Assert.That(response.Headers.CacheControl?.NoStore, Is.True);

            // Bez liste, bez ID-jeva dodela (ni vidljivih ni skrivenih) i bez detalja izuzetka ili baze.
            Assert.That(json.RootElement.TryGetProperty("assignments", out _), Is.False);
            Assert.That(body, Does.Not.Contain(DevelopmentLockData.LockedAssignmentId.ToString()));
            Assert.That(body, Does.Not.Contain(DevelopmentAssignmentData.OibAssignmentId.ToString()));
            Assert.That(body, Does.Not.Contain(HiddenPrerequisiteId.ToString()));
            foreach (var detail in new[] { "Exception", "Npgsql", "Postgres", "   at ", "127.0.0.1", "IAssignmentPrerequisiteStore", "IAttemptOutcomeReader" })
            {
                Assert.That(body, Does.Not.Contain(detail));
            }
        });

        return correlationId!;
    }

    // Port na kome niko ne sluša; lozinka nije prava tajna, konekcija nikad ne stigne do servera.
    private static string UnreachableConnectionString()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        return new NpgsqlConnectionStringBuilder
        {
            Host = "127.0.0.1",
            Port = port,
            Database = "unreachable",
            Username = "unreachable",
            Password = "not-a-secret",
            Timeout = 2,
            Pooling = false
        }.ConnectionString;
    }

    private sealed class ThrowingOutcomeReader : IAttemptOutcomeReader
    {
        public ValueTask<IReadOnlyList<AttemptOutcomeSnapshot>> GetForStudentAsync(
            string studentId,
            IReadOnlyCollection<Guid> assignmentIds,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromException<IReadOnlyList<AttemptOutcomeSnapshot>>(
                new TimeoutException("attempt outcomes unavailable"));
    }

    private sealed class FixedSession(string token, Guid userId) : ISessionManager
    {
        public Task<ValidateSession?> ValidateAsync(string value, CancellationToken ct = default)
            => Task.FromResult<ValidateSession?>(
                value == token ? new ValidateSession(Guid.NewGuid(), userId, AuthLevel.Active) : null);

        public Task<int> RevokeAllForUser(Guid ownerUserId, string reason, CancellationToken ct = default)
            => Task.FromResult(0);

        public Task<bool> RevokeSession(Guid ownerUserId, Guid sessionHandle, CancellationToken ct = default)
            => Task.FromResult(false);

        public Task<IReadOnlyList<SessionInfo>> ListForUser(Guid ownerUserId, CancellationToken ct = default)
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
