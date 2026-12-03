using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Platform.Audit.Composition;
using Platform.Identity.Services.Sessions;
using Platform.Identity.Testing;
using Testcontainers.PostgreSql;

namespace Platform.MyAssignments.Tests;

// ASN-02: prava prijava, prava sesija u PostgreSQL-u i prava odjava (bez lažnog ISessionManager-a).
// Opozvana sesija posle odjave više ne daje pristup listi.
[TestFixture]
[NonParallelizable]
public class MyAssignmentsRealSessionTests
{
    private const string Route = "/api/me/assignments";
    private const string Email = "student@example.com";
    private const string Password = "RealSessionTest-Password-1";

    // Program čita i lokalni .env, ali prava promenljiva okruženja ima prednost; tako API koristi samo test bazu.
    private static readonly string[] EnvironmentKeys =
        ["ConnectionStrings__Identity", "ConnectionStrings__Audit", "Seed__DevelopmentPassword"];

    private readonly PostgreSqlContainer _database = new PostgreSqlBuilder("postgres:15-alpine")
        .WithDatabase("myassignments_test")
        .WithUsername("postgres")
        .WithPassword("postgres")
        .Build();

    private readonly Dictionary<string, string?> _previousEnvironment = new();
    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;

    [OneTimeSetUp]
    public async Task StartAsync()
    {
        await _database.StartAsync();
        var connectionString = _database.GetConnectionString();
        await AuditPersistenceExtensions.MigrateAuditDatabaseAsync(connectionString);

        foreach (var key in EnvironmentKeys)
        {
            _previousEnvironment[key] = Environment.GetEnvironmentVariable(key);
        }

        Environment.SetEnvironmentVariable("ConnectionStrings__Identity", connectionString);
        Environment.SetEnvironmentVariable("ConnectionStrings__Audit", connectionString);
        Environment.SetEnvironmentVariable("Seed__DevelopmentPassword", Password);

        // Development pri startu primenjuje identity migracije i pravi razvojne naloge (student@example.com).
        _factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder => builder.UseEnvironment("Development"));
        _client = _factory.CreateCsrfClient();
    }

    [OneTimeTearDown]
    public async Task StopAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
        await _database.DisposeAsync();

        foreach (var (key, value) in _previousEnvironment)
        {
            Environment.SetEnvironmentVariable(key, value);
        }
    }

    [Test]
    public async Task Login_List_Logout_RevokedSessionIsRejected()
    {
        var login = await _client.PostAsJsonAsync("/api/auth/login", new { Email, Password });
        Assert.That(login.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var session = SessionTokenFrom(login);

        var list = await SendWithSessionAsync(HttpMethod.Get, Route, session);
        Assert.That(list.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        using (var json = JsonDocument.Parse(await list.Content.ReadAsStringAsync()))
        {
            Assert.That(json.RootElement.GetProperty("assignments").GetArrayLength(), Is.GreaterThan(0));
        }

        var logout = await SendWithSessionAsync(HttpMethod.Post, "/api/auth/logout", session);
        Assert.That(logout.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));

        var afterLogout = await SendWithSessionAsync(HttpMethod.Get, Route, session);
        Assert.That(afterLogout.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(await afterLogout.Content.ReadAsStringAsync(), Does.Not.Contain("assignmentId"));
    }

    [Test]
    public async Task WrongPassword_GivesNoSession_AndListStaysClosed()
    {
        var login = await _client.PostAsJsonAsync("/api/auth/login", new { Email, Password = "pogresna-lozinka-123" });

        Assert.That(login.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(HasSessionCookie(login), Is.False);

        var list = await _client.GetAsync(Route);
        Assert.That(list.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    private async Task<HttpResponseMessage> SendWithSessionAsync(HttpMethod method, string url, string session)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Add("Cookie", $"{SessionCookie.Name}={session}");
        return await _client.SendAsync(request);
    }

    private static bool HasSessionCookie(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out var cookies)
        && cookies.Any(c => c.StartsWith(SessionCookie.Name + "=", StringComparison.Ordinal)
                            && !c.StartsWith(SessionCookie.Name + "=;", StringComparison.Ordinal));

    private static string SessionTokenFrom(HttpResponseMessage response)
    {
        var cookie = response.Headers.GetValues("Set-Cookie")
            .Single(c => c.StartsWith(SessionCookie.Name + "=", StringComparison.Ordinal));
        return cookie[(SessionCookie.Name.Length + 1)..].Split(';')[0];
    }
}
