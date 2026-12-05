using System.Net;
using System.Net.Sockets;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Platform.AssignmentPrerequisites.Domain;
using Platform.AssignmentPrerequisites.Infrastructure.Persistence;
using Testcontainers.PostgreSql;
using static Platform.AssignmentPrerequisites.Tests.Support.TestData;

namespace Platform.AssignmentPrerequisites.Tests;

// ASN-07 TIM 16 (Dimitrije Pešić), celina 5: pravo PostgreSQL skladište preduslova pod otkazom i istovremenim upisom.
// Dopuna Jovanovih PostgresStoreIntegrationTests (oni pokrivaju upis, čitanje, duplikat, ciklus, dva istovremena upisa
// i ograničenja baze) i CleanDatabaseMigrationTests. Ovde je samo ono što tamo nema:
//   - otkazan upis dok čeka zaključavanje kursa: izlazi OperationCanceledException, ništa nije upisano, kurs nije blokiran;
//   - odbijen upis (ciklus) ne ostavlja zaključan kurs;
//   - tri istovremena upisa koji zajedno prave ciklus: u bazi nikad ne završi ciklus;
//   - nedostupna baza: čitanje baca grešku, a ne vraća praznu listu (prazna lista bi značila "nema preduslova" = otključano).
// Kao i CleanDatabaseMigrationTests, svaka klasa dobija svoj privremeni PostgreSQL (Testcontainers), pa radi i u CI-ju,
// gde ConnectionStrings__Assignments nije postavljen. Potreban je pokrenut Docker.
[TestFixture]
[Category("Integration")]
[NonParallelizable]
public sealed class PostgresStoreFailureIntegrationTests
{
    // Isti prostor ključeva kao PostgresAssignmentPrerequisiteStore.CourseLockNamespace (privatna konstanta).
    private const int CourseLockNamespace = 7007;

    private readonly PostgreSqlContainer _database = new PostgreSqlBuilder("postgres:17-alpine")
        .WithDatabase("asn07_failure")
        .WithUsername("asn07_test")
        .Build();

    private string _connectionString = null!;
    private string _course = null!;

    [OneTimeSetUp]
    public async Task StartDatabaseAndMigrate()
    {
        await _database.StartAsync();
        _connectionString = _database.GetConnectionString();

        await using AssignmentPrerequisitesDbContext db = CreateContext(_connectionString);
        await db.Database.MigrateAsync();
    }

    [OneTimeTearDown]
    public async Task StopDatabase() => await _database.DisposeAsync();

    // Svaki test ima svoj kurs, pa podaci i zaključavanja jednog testa ne utiču na drugi.
    [SetUp]
    public void NewCourse() => _course = "m5-" + Guid.NewGuid().ToString("N")[..20];

    // Otkazivanje tokom čekanja na zaključavanje kursa: izuzetak otkazivanja izlazi iz pravog skladišta,
    // transakcija se poništi, a posle toga kurs nije blokiran.
    [Test]
    public async Task Add_WhenCancelledWhileWaitingForCourseLock_PropagatesCancellation_AndWritesNothing()
    {
        Guid x = Guid.NewGuid();
        Guid y = Guid.NewGuid();

        await using (var holder = new NpgsqlConnection(_connectionString))
        {
            await holder.OpenAsync();
            await ExecuteAsync(holder, "SELECT pg_advisory_lock(@ns, hashtext(@course))");

            using var cancellation = new CancellationTokenSource();
            Task<AddPrerequisiteOutcome> pending = AddInOwnContextAsync(Requires(x, y, course: _course), cancellation.Token);

            // Otkazuje se tek kad upis stvarno čeka na zaključavanje u bazi.
            await WaitUntilAsync(async () => await CountWaitingAdvisoryLocksAsync() > 0);
            await cancellation.CancelAsync();

            Assert.That(async () => await pending, Throws.InstanceOf<OperationCanceledException>());

            await ExecuteAsync(holder, "SELECT pg_advisory_unlock(@ns, hashtext(@course))");
        }

        Assert.That(await ReadCourseAsync(), Is.Empty, "otkazan upis nije ostavio red");

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        Assert.That(
            await AddInOwnContextAsync(Requires(x, y, course: _course), timeout.Token),
            Is.EqualTo(AddPrerequisiteOutcome.Added),
            "kurs nije ostao zaključan");
    }

    // Odbijen upis (ciklus, pa duplikat) vraća ishod bez commit-a; transakcija i zaključavanje kursa se oslobode.
    [Test]
    public async Task Add_AfterRejectedWrites_ReleasesCourseLock_AndLeavesNoExtraRows()
    {
        Guid a = Guid.NewGuid();
        Guid b = Guid.NewGuid();
        Guid c = Guid.NewGuid();
        Guid d = Guid.NewGuid();

        await using AssignmentPrerequisitesDbContext db = CreateContext(_connectionString);
        var store = new PostgresAssignmentPrerequisiteStore(db);
        await store.AddAsync(Requires(b, a, course: _course));
        await store.AddAsync(Requires(c, b, course: _course));

        Assert.That(await store.AddAsync(Requires(a, c, course: _course)), Is.EqualTo(AddPrerequisiteOutcome.WouldCreateCycle));
        Assert.That(await store.AddAsync(Requires(c, b, course: _course)), Is.EqualTo(AddPrerequisiteOutcome.Duplicate));

        // Kontekst koji je odbio upis je i dalje otvoren, a u bazi nema zaključavanja ovog kursa.
        Assert.That(await CountAdvisoryLocksAsync(), Is.EqualTo(0));

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        Assert.That(
            await AddInOwnContextAsync(Requires(d, a, course: _course), timeout.Token),
            Is.EqualTo(AddPrerequisiteOutcome.Added));
        Assert.That(await store.AddAsync(Requires(d, b, course: _course)), Is.EqualTo(AddPrerequisiteOutcome.Added),
            "isti kontekst posle odbijanja i dalje radi");
        Assert.That(await ReadCourseAsync(), Has.Count.EqualTo(4));
    }

    // Tri nastavnika istovremeno dodaju A→B, B→C i C→A. Svaka dva su u redu, sva tri su ciklus.
    // Zaključavanje kursa mora da propusti tačno dva, i to u svakom ponavljanju.
    [Test]
    public async Task ConcurrentTriangle_NeverStoresACycle([Range(1, 5)] int round)
    {
        Guid a = Guid.NewGuid();
        Guid b = Guid.NewGuid();
        Guid c = Guid.NewGuid();

        AddPrerequisiteOutcome[] outcomes = await Task.WhenAll(
            AddInOwnContextAsync(Requires(a, b, course: _course)),
            AddInOwnContextAsync(Requires(b, c, course: _course)),
            AddInOwnContextAsync(Requires(c, a, course: _course)));

        Assert.That(outcomes, Is.EquivalentTo(new[]
        {
            AddPrerequisiteOutcome.Added,
            AddPrerequisiteOutcome.Added,
            AddPrerequisiteOutcome.WouldCreateCycle
        }));

        IReadOnlyList<AssignmentPrerequisite> stored = await ReadCourseAsync();
        Assert.That(stored, Has.Count.EqualTo(2));

        // Nijedna od tri veze ne bi smela da zatvori ciklus nad onim što je ostalo u bazi, osim one koja je odbijena.
        AssignmentPrerequisite[] all = [Requires(a, b, course: _course), Requires(b, c, course: _course), Requires(c, a, course: _course)];
        AssignmentPrerequisite missing = all.Single(p => !PrerequisiteGraph.IsDuplicate(stored, p));
        Assert.That(PrerequisiteGraph.WouldCreateCycle(stored, missing), Is.True);
    }

    // Nedostupna baza: čitanje preduslova mora da pukne. Prazna lista bi gate i prikaz pretvorila u "otključano".
    // Greška nije OperationCanceledException, pa je AssignmentLockService (P4) mapira u "nedostupno" (503).
    [Test]
    public async Task Read_WhenDatabaseUnreachable_ThrowsInsteadOfReturningNoPrerequisites()
    {
        await using AssignmentPrerequisitesDbContext db = CreateContext(UnreachableConnectionString());
        var store = new PostgresAssignmentPrerequisiteStore(db);

        Exception? error = null;
        IReadOnlyList<AssignmentPrerequisite>? result = null;
        try
        {
            result = await store.GetForAssignmentAsync(Guid.NewGuid());
        }
        catch (Exception exception)
        {
            error = exception;
        }

        TestContext.Out.WriteLine($"Greška nedostupne baze: {error?.GetType().FullName}");
        Assert.Multiple(() =>
        {
            Assert.That(result, Is.Null, "nedostupna baza ne sme da izgleda kao dodela bez preduslova");
            Assert.That(error, Is.Not.Null);
            Assert.That(error, Is.Not.InstanceOf<OperationCanceledException>());
        });
    }

    // Nedostupna baza pri upisu: nema ishoda "Added".
    [Test]
    public async Task Add_WhenDatabaseUnreachable_Throws()
    {
        await using AssignmentPrerequisitesDbContext db = CreateContext(UnreachableConnectionString());
        var store = new PostgresAssignmentPrerequisiteStore(db);

        Exception? error = null;
        AddPrerequisiteOutcome? outcome = null;
        try
        {
            outcome = await store.AddAsync(Requires(Guid.NewGuid(), Guid.NewGuid(), course: _course));
        }
        catch (Exception exception)
        {
            error = exception;
        }

        TestContext.Out.WriteLine($"Greška nedostupne baze: {error?.GetType().FullName}");
        Assert.Multiple(() =>
        {
            Assert.That(outcome, Is.Null, "nedostupna baza ne sme da prijavi ishod upisa");
            Assert.That(error, Is.Not.Null);
            Assert.That(error, Is.Not.InstanceOf<OperationCanceledException>());
        });
    }

    private async Task<AddPrerequisiteOutcome> AddInOwnContextAsync(
        AssignmentPrerequisite prerequisite,
        CancellationToken cancellationToken = default)
    {
        await Task.Yield();
        await using AssignmentPrerequisitesDbContext db = CreateContext(_connectionString);
        return await new PostgresAssignmentPrerequisiteStore(db).AddAsync(prerequisite, cancellationToken);
    }

    private async Task<IReadOnlyList<AssignmentPrerequisite>> ReadCourseAsync()
    {
        await using AssignmentPrerequisitesDbContext db = CreateContext(_connectionString);
        return await new PostgresAssignmentPrerequisiteStore(db).GetForCourseAsync(_course);
    }

    private async Task ExecuteAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("ns", CourseLockNamespace);
        command.Parameters.AddWithValue("course", _course);
        await command.ExecuteNonQueryAsync();
    }

    private Task<long> CountWaitingAdvisoryLocksAsync() =>
        ScalarAsync("SELECT count(*) FROM pg_locks WHERE locktype = 'advisory' AND NOT granted");

    private Task<long> CountAdvisoryLocksAsync() =>
        ScalarAsync("SELECT count(*) FROM pg_locks WHERE locktype = 'advisory'");

    private async Task<long> ScalarAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return (long)(await command.ExecuteScalarAsync())!;
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(15);
        while (!await condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                Assert.Fail("Uslov nije ispunjen na vreme.");
            }

            await Task.Delay(50);
        }
    }

    // Port na kome sigurno niko ne sluša: OS dodeli slobodan port, a listener se odmah zatvori.
    // Lozinka nije prava tajna; konekcija nikad ne stigne do servera.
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

    private static AssignmentPrerequisitesDbContext CreateContext(string connectionString)
    {
        var options = new DbContextOptionsBuilder<AssignmentPrerequisitesDbContext>();
        options.UseAssignmentPrerequisitesNpgsql(connectionString);
        return new AssignmentPrerequisitesDbContext(options.Options);
    }
}
