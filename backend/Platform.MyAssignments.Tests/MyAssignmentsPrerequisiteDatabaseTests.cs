using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Platform.Api.Modules.MyAssignments;
using Platform.AssignmentOverview.Infrastructure;
using Platform.AssignmentPrerequisites.Contracts;
using Platform.AssignmentPrerequisites.Infrastructure;
using Platform.AssignmentPrerequisites.Infrastructure.Persistence;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Models.Sessions;
using Platform.Identity.Services.Sessions;
using Testcontainers.PostgreSql;

namespace Platform.MyAssignments.Tests;

// ASN-07 (Jovan, celina 5): API sam povezuje PostgreSQL skladište preduslova kada je
// AssignmentPrerequisites:UseDatabase=true. Pri pokretanju (Development) primeni migraciju na praznu bazu,
// upiše razvojne preduslove i "Moji zadaci" ih čita iz baze. Bez podešavanja ostaje skladište u memoriji.
// Zamenjena je samo sesija (FixedSession), kao u ostalim HTTP testovima ovog projekta.
[TestFixture]
[Category("Integration")]
[NonParallelizable]
public sealed class MyAssignmentsPrerequisiteDatabaseTests
{
    private const string Route = "/api/me/assignments";
    private const string Token = "asn07-db-session-token";

    private readonly PostgreSqlContainer _database = new PostgreSqlBuilder("postgres:17-alpine")
        .WithDatabase("asn07_api")
        .WithUsername("asn07_test")
        .WithPassword(Guid.NewGuid().ToString("N"))
        .Build();

    private const string ConnectionStringVariable = "ConnectionStrings__Assignments";

    private string _connectionString = null!;
    private string? _previousConnectionString;

    // Connection string ide kroz promenljivu okruženja jer ona ima prednost nad lokalnim .env fajlom
    // (LocalEnvFile ne prepisuje ključ koji je stvarno postavljen u okruženju).
    [OneTimeSetUp]
    public async Task StartDatabase()
    {
        await _database.StartAsync();
        _connectionString = _database.GetConnectionString();

        _previousConnectionString = Environment.GetEnvironmentVariable(ConnectionStringVariable);
        Environment.SetEnvironmentVariable(ConnectionStringVariable, _connectionString);
    }

    [OneTimeTearDown]
    public async Task StopDatabase()
    {
        Environment.SetEnvironmentVariable(ConnectionStringVariable, _previousConnectionString);
        await _database.DisposeAsync();
    }

    [Test, Order(1)]
    public async Task UseDatabase_MigratesSeedsAndServesLocksFromPostgres()
    {
        using WebApplicationFactory<Program> factory = CreateHost(useDatabase: true);
        using HttpClient client = factory.CreateClient();

        HttpResponseMessage response = await client.SendAsync(Get());
        string body = await response.Content.ReadAsStringAsync();

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), body);
        using JsonDocument json = JsonDocument.Parse(body);
        var items = json.RootElement.GetProperty("assignments").EnumerateArray()
            .ToDictionary(a => a.GetProperty("assignmentId").GetGuid());

        using IServiceScope scope = factory.Services.CreateScope();
        Assert.Multiple(() =>
        {
            Assert.That(
                scope.ServiceProvider.GetRequiredService<IAssignmentPrerequisiteStore>(),
                Is.InstanceOf<PostgresAssignmentPrerequisiteStore>());
            Assert.That(items[DevelopmentLockData.LockedAssignmentId].GetProperty("isLocked").GetBoolean(), Is.True);
            Assert.That(
                items[DevelopmentLockData.LockedAssignmentId].GetProperty("missingAssignmentIds")
                    .EnumerateArray().Select(x => x.GetGuid()),
                Is.EquivalentTo(new[] { DevelopmentAssignmentData.OibAssignmentId }));
            Assert.That(items[DevelopmentLockData.UnlockedAssignmentId].GetProperty("isLocked").GetBoolean(), Is.False);
        });

        Assert.That(await CountRowsAsync(), Is.EqualTo(DevelopmentLockData.CreatePrerequisites().Count));
    }

    // Drugo pokretanje nad istom bazom: migracija ne radi ništa, a razvojni preduslovi se ne dupliraju.
    [Test, Order(2)]
    public async Task SecondStart_DoesNotDuplicateSeed()
    {
        using WebApplicationFactory<Program> factory = CreateHost(useDatabase: true);
        using HttpClient client = factory.CreateClient();

        HttpResponseMessage response = await client.SendAsync(Get());

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await CountRowsAsync(), Is.EqualTo(DevelopmentLockData.CreatePrerequisites().Count));
    }

    [Test]
    public void WithoutSetting_PrerequisitesStayInMemory()
    {
        using WebApplicationFactory<Program> factory = CreateHost(useDatabase: false);
        using IServiceScope scope = factory.Services.CreateScope();

        Assert.That(
            scope.ServiceProvider.GetRequiredService<IAssignmentPrerequisiteStore>(),
            Is.InstanceOf<InMemoryAssignmentPrerequisiteStore>());
    }

    private WebApplicationFactory<Program> CreateHost(bool useDatabase) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            if (useDatabase)
            {
                builder.UseSetting(MyAssignmentsModule.UsePrerequisiteDatabaseKey, "true");
            }

            builder.ConfigureServices(services =>
            {
                services.RemoveAll<ISessionManager>();
                services.AddSingleton<ISessionManager>(
                    new FixedSession(Token, Guid.Parse(DevelopmentAssignmentData.StudentId)));
            });
        });

    private async Task<int> CountRowsAsync()
    {
        var options = new DbContextOptionsBuilder<AssignmentPrerequisitesDbContext>();
        options.UseAssignmentPrerequisitesNpgsql(_connectionString);
        await using var db = new AssignmentPrerequisitesDbContext(options.Options);
        return await db.Prerequisites.CountAsync();
    }

    private static HttpRequestMessage Get()
    {
        var request = new HttpRequestMessage(HttpMethod.Get, Route);
        request.Headers.Add("Cookie", $"{SessionCookie.Name}={Token}");
        return request;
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
}
