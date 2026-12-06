using System.Net;
using System.Net.Sockets;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Platform.AssignmentPrerequisites.Composition;
using Platform.AssignmentPrerequisites.Contracts;
using Platform.AssignmentPrerequisites.Domain;
using Platform.AssignmentPrerequisites.Infrastructure.Persistence;
using Testcontainers.PostgreSql;
using static Platform.AssignmentPrerequisites.Tests.Support.TestData;

namespace Platform.AssignmentPrerequisites.Tests;

// ASN-07: priprema baze pri pokretanju API-ja (AssignmentPrerequisitesDatabase.MigrateAndSeedAsync) nad praznim
// PostgreSQL-om iz Testcontainers-a. Registracija je ista kao u API-ju (AddAssignmentPrerequisites).
[TestFixture]
[Category("Integration")]
[NonParallelizable]
public class AssignmentPrerequisitesDatabaseTests
{
    private readonly PostgreSqlContainer _database = new PostgreSqlBuilder("postgres:17-alpine")
        .WithDatabase("asn07_startup")
        .WithUsername("asn07_test")
        .WithPassword(Guid.NewGuid().ToString("N"))
        .Build();

    private string _connectionString = null!;

    [OneTimeSetUp]
    public async Task StartDatabase()
    {
        await _database.StartAsync();
        _connectionString = _database.GetConnectionString();
    }

    [OneTimeTearDown]
    public async Task StopDatabase() => await _database.DisposeAsync();

    // Redosled je bitan: prvi test radi na praznoj bazi, drugi na već pripremljenoj.
    [Test, Order(1)]
    public async Task FirstStart_MigratesEmptyDatabase_AndSeeds()
    {
        await using ServiceProvider services = CreateServices(_connectionString);

        AssignmentPrerequisitesDatabaseResult result =
            await AssignmentPrerequisitesDatabase.MigrateAndSeedAsync(services, Seed());

        string[] pending = await PendingMigrationsAsync(services);
        IReadOnlyList<AssignmentPrerequisite> rows = await CourseRowsAsync(services);

        Assert.Multiple(() =>
        {
            Assert.That(result.Status, Is.EqualTo(AssignmentPrerequisitesDatabaseStatus.Ready));
            Assert.That(result.AddedCount, Is.EqualTo(2));
            Assert.That(pending, Is.Empty);
            Assert.That(rows, Has.Count.EqualTo(2));
        });
    }

    [Test, Order(2)]
    public async Task SecondStart_AddsNothing_AndKeepsData()
    {
        await using ServiceProvider services = CreateServices(_connectionString);

        AssignmentPrerequisitesDatabaseResult result =
            await AssignmentPrerequisitesDatabase.MigrateAndSeedAsync(services, Seed());

        IReadOnlyList<AssignmentPrerequisite> rows = await CourseRowsAsync(services);

        Assert.Multiple(() =>
        {
            Assert.That(result.Status, Is.EqualTo(AssignmentPrerequisitesDatabaseStatus.Ready));
            Assert.That(result.AddedCount, Is.Zero, "ponovno pokretanje ne pravi duplikate");
            Assert.That(rows, Has.Count.EqualTo(2));
        });
    }

    // Nedostupna baza: ishod je vrednost, a ne izuzetak, pa pokretanje API-ja ne puca.
    [Test]
    public async Task UnreachableDatabase_ReportsUnavailable_WithoutException()
    {
        await using ServiceProvider services = CreateServices(UnreachableConnectionString());

        AssignmentPrerequisitesDatabaseResult result =
            await AssignmentPrerequisitesDatabase.MigrateAndSeedAsync(services, Seed());

        Assert.Multiple(() =>
        {
            Assert.That(result.Status, Is.EqualTo(AssignmentPrerequisitesDatabaseStatus.DatabaseUnavailable));
            Assert.That(result.AddedCount, Is.Zero);
        });
    }

    [Test]
    public void Registration_WithoutConnectionString_RegistersNothing()
    {
        var services = new ServiceCollection();

        AssignmentPrerequisitesRegistration result = services.AddAssignmentPrerequisites("  ");

        Assert.That(result, Is.EqualTo(AssignmentPrerequisitesRegistration.MissingConnectionString));
        Assert.That(services, Is.Empty);
    }

    private static AssignmentPrerequisite[] Seed() =>
    [
        Requires(AssignmentB, AssignmentA),
        Requires(AssignmentC, AssignmentB)
    ];

    private static ServiceProvider CreateServices(string connectionString)
    {
        var services = new ServiceCollection();
        Assert.That(
            services.AddAssignmentPrerequisites(connectionString),
            Is.EqualTo(AssignmentPrerequisitesRegistration.Registered));
        return services.BuildServiceProvider();
    }

    private static async Task<string[]> PendingMigrationsAsync(IServiceProvider services)
    {
        await using AsyncServiceScope scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AssignmentPrerequisitesDbContext>();
        return (await db.Database.GetPendingMigrationsAsync()).ToArray();
    }

    private static async Task<IReadOnlyList<AssignmentPrerequisite>> CourseRowsAsync(IServiceProvider services)
    {
        await using AsyncServiceScope scope = services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IAssignmentPrerequisiteStore>();
        return await store.GetForCourseAsync(Course);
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
}
