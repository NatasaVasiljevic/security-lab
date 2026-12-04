using Microsoft.EntityFrameworkCore;
using Npgsql;
using Platform.AssignmentPrerequisites.Domain;
using Platform.AssignmentPrerequisites.Infrastructure.Persistence;
using Testcontainers.PostgreSql;
using static Platform.AssignmentPrerequisites.Tests.Support.TestData;

namespace Platform.AssignmentPrerequisites.Tests;

// ASN-07: migracija na potpuno praznoj bazi. Testcontainers pokreće novi PostgreSQL (ista verzija kao
// docker-compose), primenjuje migracije i proverava šta je napravljeno. Potreban je pokrenut Docker.
[TestFixture]
[Category("Integration")]
[NonParallelizable]
public class CleanDatabaseMigrationTests
{
    private const string Schema = AssignmentPrerequisitesDbContext.Schema;

    private readonly PostgreSqlContainer _database = new PostgreSqlBuilder("postgres:17-alpine")
        .WithDatabase("asn07_clean")
        .WithUsername("asn07_test")
        .WithPassword(Guid.NewGuid().ToString("N"))
        .Build();

    private string _connectionString = null!;
    private int _appliedBeforeMigration;

    [OneTimeSetUp]
    public async Task StartCleanDatabaseAndMigrate()
    {
        await _database.StartAsync();
        _connectionString = _database.GetConnectionString();

        await using AssignmentPrerequisitesDbContext db = CreateContext();
        _appliedBeforeMigration = (await db.Database.GetAppliedMigrationsAsync()).Count();

        await db.Database.MigrateAsync();
    }

    [OneTimeTearDown]
    public async Task StopDatabase() => await _database.DisposeAsync();

    [Test]
    public async Task CleanDatabase_GetsAllMigrations()
    {
        await using AssignmentPrerequisitesDbContext db = CreateContext();

        string[] all = db.Database.GetMigrations().ToArray();
        string[] applied = (await db.Database.GetAppliedMigrationsAsync()).ToArray();
        string[] pending = (await db.Database.GetPendingMigrationsAsync()).ToArray();

        Assert.Multiple(() =>
        {
            Assert.That(_appliedBeforeMigration, Is.Zero, "baza nije bila prazna");
            Assert.That(all, Is.Not.Empty);
            Assert.That(applied, Is.EqualTo(all));
            Assert.That(pending, Is.Empty);
        });
    }

    [Test]
    public async Task Migration_CreatesKeyAndCheckConstraints()
    {
        string[] constraints = await ReadNamesAsync(
            $"""
            SELECT c.conname
            FROM pg_constraint c
            JOIN pg_class t ON t.oid = c.conrelid
            JOIN pg_namespace n ON n.oid = t.relnamespace
            WHERE n.nspname = '{Schema}' AND t.relname = 'prerequisites' AND c.contype IN ('p', 'c')
            """);

        Assert.That(constraints, Is.EquivalentTo(new[]
        {
            "pk_prerequisites",
            "ck_prerequisites_not_self",
            "ck_prerequisites_completion_requirement",
            "ck_prerequisites_course_id_format"
        }));
    }

    [Test]
    public async Task Migration_CreatesIndexes()
    {
        string[] indexes = await ReadNamesAsync(
            $"SELECT indexname FROM pg_indexes WHERE schemaname = '{Schema}' AND tablename = 'prerequisites'");

        Assert.That(indexes, Is.SupersetOf(new[]
        {
            "ix_prerequisites_course_id",
            "ix_prerequisites_required_assignment_id"
        }));
    }

    // Istorija migracija je u šemi modula, pa migracije ASN-07 ne diraju tuđe šeme.
    [Test]
    public async Task MigrationHistory_IsInOwnSchema()
    {
        string[] schemas = await ReadNamesAsync(
            "SELECT table_schema FROM information_schema.tables WHERE table_name = '__EFMigrationsHistory'");

        Assert.That(schemas, Is.EqualTo(new[] { Schema }));
    }

    [Test]
    public async Task MigrationRunTwice_ChangesNothing()
    {
        await using AssignmentPrerequisitesDbContext db = CreateContext();
        int before = (await db.Database.GetAppliedMigrationsAsync()).Count();

        await db.Database.MigrateAsync();

        Assert.That((await db.Database.GetAppliedMigrationsAsync()).Count(), Is.EqualTo(before));
    }

    [Test]
    public async Task Store_OnCleanDatabase_AddsAndRejectsCycle()
    {
        Guid a = Guid.NewGuid();
        Guid b = Guid.NewGuid();

        await using AssignmentPrerequisitesDbContext db = CreateContext();
        var store = new PostgresAssignmentPrerequisiteStore(db);

        AddPrerequisiteOutcome added = await store.AddAsync(Requires(b, a));
        AddPrerequisiteOutcome cycle = await store.AddAsync(Requires(a, b));

        Assert.Multiple(() =>
        {
            Assert.That(added, Is.EqualTo(AddPrerequisiteOutcome.Added));
            Assert.That(cycle, Is.EqualTo(AddPrerequisiteOutcome.WouldCreateCycle));
        });
    }

    private async Task<string[]> ReadNamesAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync();

        var names = new List<string>();
        while (await reader.ReadAsync())
        {
            names.Add(reader.GetString(0));
        }

        return names.ToArray();
    }

    private AssignmentPrerequisitesDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<AssignmentPrerequisitesDbContext>();
        options.UseAssignmentPrerequisitesNpgsql(_connectionString);
        return new AssignmentPrerequisitesDbContext(options.Options);
    }
}
