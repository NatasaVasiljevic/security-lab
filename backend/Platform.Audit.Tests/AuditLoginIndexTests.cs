using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using NUnit.Framework;
using Platform.Audit.Application;
using Platform.Audit.Contracts;
using Platform.Audit.Infrastructure.Persistence;
using static Platform.Audit.Tests.AuditDraftExamples;

namespace Platform.Audit.Tests;

[TestFixture]
[Category("AuditPostgres")]
[NonParallelizable]
public sealed class AuditLoginIndexTests
{
    private const string PreviousMigration = "20261109174807_ProtectAuditHistory";
    private const string IndexName = "ix_audit_events_login_account_time_id";

    [Test]
    public async Task Migrate_ExistingLoginHistory_AddsUsableIndexAndPreservesDataAcrossDowngrade()
    {
        var configured = Environment.GetEnvironmentVariable("AUDIT_TEST_ADMIN_CONNECTION_STRING");
        if (string.IsNullOrWhiteSpace(configured))
            Assert.Ignore("Run scripts/audit/test-postgres.ps1 for isolated PostgreSQL index tests.");

        var database = "audit_index_" + Guid.NewGuid().ToString("N");
        var admin = new NpgsqlConnectionStringBuilder(configured) { Pooling = false }.ConnectionString;
        await SqlAsync(admin, $"CREATE DATABASE \"{database}\" TEMPLATE template0");
        try
        {
            var connectionString = new NpgsqlConnectionStringBuilder(admin) { Database = database }.ConnectionString;
            var options = new DbContextOptionsBuilder<AuditDbContext>().UseNpgsql(connectionString,
                postgres => postgres.MigrationsHistoryTable("__EFMigrationsHistory", "audit")).Options;
            await using var db = new AuditDbContext(options);
            var migrator = db.GetService<IMigrator>();
            await migrator.MigrateAsync(PreviousMigration);
            Assert.That(await IndexCountAsync(connectionString), Is.Zero);

            // Synthetic successful logins: one account owns 1% of the history.
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO audit.audit_events
                    (id, occurred_at, actor_kind, actor_id, event_type, outcome, resource_type,
                     resource_id, correlation_id, details, schema_version)
                SELECT md5('event-' || n::text)::uuid,
                    TIMESTAMPTZ '2026-12-01 00:00:00+00' - n * INTERVAL '1 second',
                    'User', account_id, 'auth.login', 'Success', 'Account', account_id::text,
                    'index-test', jsonb_build_object(), 1
                FROM (SELECT n, CASE WHEN n % 100 = 0 THEN {UserId}
                    ELSE md5('account-' || n::text)::uuid END AS account_id
                    FROM generate_series(1, 10000) AS n) AS history
                """);
            var store = new PostgresAuditEventStore(db);
            Assert.That(await store.AppendAsync(AuditEventExamples.ValidEvent(Guid.NewGuid(),
                DateTimeOffset.UtcNow, new AuditEventDraft(AuditEventTypes.AuthLogout, AuditOutcome.Success),
                UserContext)), Is.EqualTo(AuditAppendStatus.Appended));
            Assert.That(await store.AppendAsync(AuditEventExamples.ValidEvent(Guid.NewGuid(),
                DateTimeOffset.UtcNow, new AuditEventDraft(AuditEventTypes.AuthLogin, AuditOutcome.Failure,
                    Details: Details(("reasonCode", "invalid_credentials"))), AnonymousContext)),
                Is.EqualTo(AuditAppendStatus.Appended));

            var from = new DateTimeOffset(2026, 11, 30, 0, 0, 0, TimeSpan.Zero);
            var to = from.AddDays(2);
            var reader = new PostgresAccountLoginEventReader(db);
            var before = await reader.ReadAsync(UserId, from, to, null, 0, 20);
            Assert.That(before.Status, Is.EqualTo(AccountLoginEventReadStatus.Ok));
            Assert.That(before.Events, Has.Count.EqualTo(20));

            await db.Database.MigrateAsync();
            Assert.That(db.Database.HasPendingModelChanges(), Is.False);
            Assert.That(await IndexCountAsync(connectionString), Is.EqualTo(1));
            Assert.That(await db.Events.CountAsync(), Is.EqualTo(10002));
            var definition = (string)(await ScalarAsync(connectionString, $"""
                SELECT pg_get_indexdef(indexrelid) FROM pg_index
                WHERE indexrelid = 'audit.{IndexName}'::regclass AND indisvalid AND NOT indisunique
                """))!;
            Assert.That(definition, Does.Contain("(resource_id, occurred_at DESC, id DESC)"));
            Assert.That(definition, Does.Contain("event_type = 'auth.login'"));
            Assert.That(definition, Does.Contain("resource_type = 'Account'"));
            var after = await reader.ReadAsync(UserId, from, to, null, 0, 20);
            Assert.That(after.Status, Is.EqualTo(AccountLoginEventReadStatus.Ok));
            Assert.That(after.Events, Is.EqualTo(before.Events));

            await db.Database.ExecuteSqlRawAsync("ANALYZE audit.audit_events");
            await db.Database.OpenConnectionAsync();
            try
            {
                // EXPLAIN the actual reader command, including its bound parameters; no planner switches.
                using var command = PostgresAccountLoginEventReader.BuildQuery(db, UserId, from, to, null, 0, 20)
                    .CreateDbCommand();
                command.CommandText = "EXPLAIN (FORMAT JSON) " + command.CommandText;
                var plan = (string)(await command.ExecuteScalarAsync())!;
                Assert.That(plan, Does.Contain(IndexName));
                Assert.That(plan, Does.Not.Contain("\"Node Type\": \"Sort\""));
            }
            finally { await db.Database.CloseConnectionAsync(); }

            await migrator.MigrateAsync(PreviousMigration);
            Assert.That(await IndexCountAsync(connectionString), Is.Zero);
            Assert.That(await db.Events.CountAsync(), Is.EqualTo(10002));
            var downgraded = await reader.ReadAsync(UserId, from, to, null, 0, 20);
            Assert.That(downgraded.Events, Is.EqualTo(before.Events));
            await db.Database.MigrateAsync();
            await db.Database.MigrateAsync();
            Assert.That(await IndexCountAsync(connectionString), Is.EqualTo(1));
            Assert.That(await db.Events.CountAsync(), Is.EqualTo(10002));
            Assert.That(await ScalarAsync(connectionString, """
                SELECT count(*) FROM pg_indexes WHERE schemaname = 'audit' AND indexname IN
                    ('ix_audit_events_course_time_id', 'ix_audit_events_correlation_id')
                """), Is.EqualTo(2L));
        }
        finally { await SqlAsync(admin, $"DROP DATABASE \"{database}\" WITH (FORCE)"); }
    }

    private static async Task<long> IndexCountAsync(string connectionString) =>
        (long)(await ScalarAsync(connectionString, $"""
            SELECT count(*) FROM pg_indexes WHERE schemaname = 'audit' AND indexname = '{IndexName}'
            """))!;

    private static async Task<object?> ScalarAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync();
    }

    private static async Task SqlAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }
}
