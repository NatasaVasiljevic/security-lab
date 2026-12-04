using Microsoft.EntityFrameworkCore;
using Npgsql;
using Team21.Acc.Infrastructure.Common;
using Team21.Acc.Infrastructure.Groups.Data;

namespace Team21.Acc.Tests.Groups;

/// <summary>
/// ACC-06 test databases on a disposable PostgreSQL server (opt-in TEAM21_ACC_TEST_POSTGRES, like
/// CoursePostgreSqlTests). The variable must point to an explicitly disposable test server whose
/// account has CREATEDB, never to an application, shared or production server.
/// <para>
/// Each <see cref="CreateAsync"/> makes a database with a generated name and applies the real migrations.
/// Disposal drops only the databases recorded here after CREATE succeeded; the database named in the
/// connection string is only used to issue CREATE/DROP DATABASE and is never dropped. Only the pools of
/// the dropped databases are cleared. Meant to be replaced by Member 1's shared fixture (M1-10).
/// </para>
/// </summary>
internal sealed class DisposableGroupsDatabases(string serverConnectionString) : IAsyncDisposable
{
    public const string ConnectionVariable = "TEAM21_ACC_TEST_POSTGRES";
    private const string DatabasePrefix = "t21_acc06_";

    private readonly List<string> _created = [];

    /// <summary>The opt-in server, or null when PostgreSQL tests are not enabled.</summary>
    public static string? ServerConnectionString =>
        Environment.GetEnvironmentVariable(ConnectionVariable) is { } value && !string.IsNullOrWhiteSpace(value)
            ? value
            : null;

    public async Task<DbContextOptions<GroupsDbContext>> CreateAsync(bool migrate = true)
    {
        // Generated name of [a-z0-9_] only, so it is safe to put into the statement
        var name = DatabasePrefix + Guid.NewGuid().ToString("N");
        await ExecuteOnServerAsync($"CREATE DATABASE \"{name}\"");
        _created.Add(name);

        var builder = new DbContextOptionsBuilder<GroupsDbContext>();
        builder.UseTeamNpgsql(ConnectionStringFor(name), GroupsDbContext.SchemaName);
        var options = builder.Options;

        if (migrate)
        {
            await using var db = new GroupsDbContext(options);
            await db.Database.MigrateAsync();
        }

        return options;
    }

    // Every recorded database gets its DROP even when an earlier one fails; failures are reported together
    public async ValueTask DisposeAsync()
    {
        var failures = new List<Exception>();
        foreach (var name in _created)
        {
            try
            {
                await using (var pooled = new NpgsqlConnection(ConnectionStringFor(name)))
                    NpgsqlConnection.ClearPool(pooled);
                await ExecuteOnServerAsync($"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)");
            }
            catch (Exception ex)
            {
                failures.Add(ex);
            }
        }
        _created.Clear();

        if (failures.Count > 0)
            throw new AggregateException("Some ACC-06 test databases could not be dropped.", failures);
    }

    private string ConnectionStringFor(string database) =>
        new NpgsqlConnectionStringBuilder(serverConnectionString) { Database = database }.ConnectionString;

    private async Task ExecuteOnServerAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(serverConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }
}
