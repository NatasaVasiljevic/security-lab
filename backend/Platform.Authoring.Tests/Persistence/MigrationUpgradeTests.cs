using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Platform.Authoring.Infrastructure.Persistence;

namespace Platform.Authoring.Tests.Persistence;

/// <summary>
/// The upgrade path for existing data (KT2): drafts stored before the LabId column existed must come out of the
/// migration with their content untouched and each with its own LabId. Runs in a throw-away database on the same
/// server, so it needs AUTHORING_TEST_CONNECTION_STRING and a user that may create databases; otherwise it is skipped.
/// </summary>
[TestFixture]
[Category("AuthoringPostgres")]
public sealed class MigrationUpgradeTests
{
    private const string InitialMigration = "20261126100437_InitialAuthoring";

    private NpgsqlConnectionStringBuilder _server = null!;
    private string _databaseName = null!;

    [OneTimeSetUp]
    public async Task CreateThrowAwayDatabase()
    {
        var configured = Environment.GetEnvironmentVariable("AUTHORING_TEST_CONNECTION_STRING");
        if (string.IsNullOrWhiteSpace(configured))
        {
            Assert.Ignore("Set AUTHORING_TEST_CONNECTION_STRING to run the migration upgrade test against PostgreSQL.");
            return;
        }

        _server = new NpgsqlConnectionStringBuilder(configured) { Pooling = false };
        _databaseName = "authoring_upgrade_" + Guid.NewGuid().ToString("N");
        await Execute(_server.ConnectionString, $"CREATE DATABASE \"{_databaseName}\"");
    }

    [OneTimeTearDown]
    public async Task DropThrowAwayDatabase()
    {
        if (_databaseName is null) return;
        NpgsqlConnection.ClearAllPools();
        await Execute(_server.ConnectionString, $"DROP DATABASE IF EXISTS \"{_databaseName}\" WITH (FORCE)");
    }

    [Test]
    public async Task Existing_drafts_keep_their_data_and_each_get_a_different_lab_id()
    {
        var connection = new NpgsqlConnectionStringBuilder(_server.ConnectionString) { Database = _databaseName }.ConnectionString;
        var owner = Guid.NewGuid();
        var ids = new[] { Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid() };

        await using (var db = OpenContext(connection))
        {
            // The database as it was before KT2: only the first migration.
            await db.GetService<IMigrator>().MigrateAsync(InitialMigration);
            for (var i = 0; i < ids.Length; i++)
            {
                await using var conn = new NpgsqlConnection(connection);
                await conn.OpenAsync();
                await using var cmd = new NpgsqlCommand(
                    "INSERT INTO authoring_drafts.drafts (\"Id\",\"OwnerId\",\"SourceTemplateId\",\"Status\",\"Title\",\"Goal\",\"LabType\",\"Version\") " +
                    "VALUES (@id,@owner,NULL,1,@title,'Old goal',1,@version)", conn);
                cmd.Parameters.AddWithValue("id", ids[i]);
                cmd.Parameters.AddWithValue("owner", owner);
                cmd.Parameters.AddWithValue("title", $"Old draft {i}");
                cmd.Parameters.AddWithValue("version", i + 1);
                await cmd.ExecuteNonQueryAsync();
            }
        }

        await using (var db = OpenContext(connection))
            await db.Database.MigrateAsync(); // up to the latest migration

        await using var check = OpenContext(connection);
        var rows = await check.Drafts.AsNoTracking().Where(d => d.OwnerId == owner).OrderBy(d => d.Title).ToListAsync();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(rows, Has.Count.EqualTo(3));
            Assert.That(rows.Select(r => r.Id), Is.EquivalentTo(ids));
            Assert.That(rows.Select(r => r.Title), Is.EqualTo(new[] { "Old draft 0", "Old draft 1", "Old draft 2" }));
            Assert.That(rows.Select(r => r.Version), Is.EqualTo(new[] { 1, 2, 3 }));
            Assert.That(rows.All(r => r.LabId != Guid.Empty), Is.True);
            Assert.That(rows.Select(r => r.LabId).Distinct().Count(), Is.EqualTo(3));
        }
    }

    private static AuthoringDbContext OpenContext(string connectionString) => new(new DbContextOptionsBuilder<AuthoringDbContext>()
        .UseNpgsql(connectionString, p => p.MigrationsHistoryTable("__EFMigrationsHistory", AuthoringDbContext.Schema))
        .Options);

    private static async Task Execute(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, connection);
        await cmd.ExecuteNonQueryAsync();
    }
}
