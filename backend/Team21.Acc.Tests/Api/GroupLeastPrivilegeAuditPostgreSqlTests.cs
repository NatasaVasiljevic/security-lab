using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Npgsql;
using Platform.Api.Services.Identity;
using Platform.Audit.Composition;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Persistence;
using Platform.Identity.Services.Sessions;
using Platform.Identity.Testing;
using Team21.Acc.Core.Groups;
using Team21.Acc.Core.Groups.Dtos;
using Team21.Acc.Core.Groups.Visibility;
using Team21.Acc.Core.Groups.Visibility.Interfaces;
using Team21.Acc.Core.Interfaces;
using Team21.Acc.Infrastructure.Common;
using Team21.Acc.Infrastructure.Groups.Data;
using Team21.Acc.Tests.Groups;
using AccountStatus = Team21.Acc.Core.Groups.Visibility.AccountStatus;
using CourseRole = Team21.Acc.Core.Groups.Visibility.CourseRole;

namespace Team21.Acc.Tests.Api;

/// <summary>
/// BL-SH-01-M2, least privilege on PostgreSQL. Groups and Audit migrated by the owner (migration) role
/// into the same database; the host runs ACC-06 with a restricted runtime role and the real central
/// TransactionalGroupAudit and PostgreSQL writer, through a real session and CSRF.
/// <para>
/// Same profile as M1's course test (category LeastPrivilegeAuditPostgreSql, TEAM21_ACC_TEST_POSTGRES as
/// the owner of a team21_m109_* database, TEAM21_ACC_TEST_AUDIT_RUNTIME, _NO_INSERT and _READER).
/// Runtime grants are the documented minimum: USAGE on groups and audit; SELECT, INSERT on groups and
/// members; UPDATE only on the members' soft-delete and update columns; SELECT and (if allowed) INSERT on
/// audit.audit_events. Doubles: the Identity store (EF in memory) and the ACC-02 / IDN / ACC-01 readers.
/// </para>
/// </summary>
[Category("LeastPrivilegeAuditPostgreSql")]
public class GroupLeastPrivilegeAuditPostgreSqlTests
{
    private const string TeacherToken = "synthetic-bl-sh-01-teacher";

    [TestCase(true)]
    [TestCase(false)]
    public async Task GroupMutationsEnforceLeastPrivilege(bool canInsertAudit)
    {
        var owner = Environment.GetEnvironmentVariable("TEAM21_ACC_TEST_POSTGRES");
        var runtime = Environment.GetEnvironmentVariable(canInsertAudit
            ? "TEAM21_ACC_TEST_AUDIT_RUNTIME"
            : "TEAM21_ACC_TEST_AUDIT_NO_INSERT");
        var reader = Environment.GetEnvironmentVariable("TEAM21_ACC_TEST_AUDIT_READER");
        if (string.IsNullOrWhiteSpace(owner) || string.IsNullOrWhiteSpace(runtime) || string.IsNullOrWhiteSpace(reader))
        {
            Assert.Ignore("Configure the owner, restricted runtime and Audit reader connections of the disposable database.");
            return;
        }

        AssertSameDisposableDatabase(owner, runtime, reader);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var ct = deadline.Token;
        var ownerOptions = Options(owner);
        await using (var migrate = new GroupsDbContext(ownerOptions))
            await migrate.Database.MigrateAsync(ct);
        await AuditPersistenceExtensions.MigrateAuditDatabaseAsync(owner, ct);
        await GrantAsync(owner, runtime, reader, canInsertAudit, ct);
        await AssertRuntimePrivilegesAsync(runtime, canInsertAudit, ct);

        var world = new World();
        await using (var seed = new GroupsDbContext(ownerOptions))
        {
            seed.Groups.Add(new Group { Id = world.GroupA, CourseId = world.Course, Name = "Group A", CreatedBy = world.Teacher });
            seed.GroupMembers.Add(new GroupMember { GroupId = world.GroupA, UserId = world.StudentA, CreatedBy = world.Teacher });
            await seed.SaveChangesAsync(ct);
        }

        try
        {
            await world.SeedSessionAsync();
            using var factory = new Host(world, Options(runtime));
            using var client = factory.CreateCsrfClient(
                new WebApplicationFactoryClientOptions { HandleCookies = false, BaseAddress = new Uri("https://localhost") });

            using var created = await SendAsync(client, HttpMethod.Post, $"/api/courses/{world.Course}/groups", new { name = "Created" }, ct);
            using var added = await SendAsync(client, HttpMethod.Post,
                $"/api/courses/{world.Course}/groups/{world.GroupA}/members", new { userId = world.StudentC }, ct);
            using var removed = await SendAsync(client, HttpMethod.Delete,
                $"/api/courses/{world.Course}/groups/{world.GroupA}/members/{world.StudentA}", null, ct);

            await using var read = new GroupsDbContext(ownerOptions);
            var createdGroup = await read.Groups.SingleOrDefaultAsync(g => g.CourseId == world.Course && g.Name == "Created", ct);
            var addedRow = await read.GroupMembers.AnyAsync(m => m.GroupId == world.GroupA && m.UserId == world.StudentC, ct);
            var removedRow = await read.GroupMembers.IgnoreQueryFilters([TeamDbContextBase.SoftDeleteFilter])
                .SingleAsync(m => m.GroupId == world.GroupA && m.UserId == world.StudentA, ct);
            var audit = await CentralGroupAudit.ReadAsync(reader, world.Course, ct);

            if (canInsertAudit)
            {
                Assert.That(created.StatusCode, Is.EqualTo(HttpStatusCode.Created));
                Assert.That(added.StatusCode, Is.EqualTo(HttpStatusCode.Created));
                Assert.That(removed.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
                Assert.That(createdGroup, Is.Not.Null);
                Assert.That(addedRow, Is.True);
                Assert.That(removedRow.IsDeleted, Is.True);
                Assert.That(audit.Select(a => a.Outcome), Is.All.EqualTo("Success"));
                Assert.That(audit.Select(a => a.Record), Is.EquivalentTo(new[]
                {
                    new GroupMutationRecord(RecordingGroupMutationAudit.GroupCreated, world.Teacher, world.Course, createdGroup!.Id, null),
                    new GroupMutationRecord(RecordingGroupMutationAudit.MemberAdded, world.Teacher, world.Course, world.GroupA, world.StudentC),
                    new GroupMutationRecord(RecordingGroupMutationAudit.MemberRemoved, world.Teacher, world.Course, world.GroupA, world.StudentA)
                }));
            }
            else
            {
                foreach (var response in new[] { created, added, removed })
                {
                    Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
                    using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
                    Assert.That(problem.RootElement.GetProperty("detail").GetString(), Is.EqualTo("Group change could not be recorded."));
                }
                Assert.That(createdGroup, Is.Null, "no group without its Audit record");
                Assert.That(addedRow, Is.False, "no membership without its Audit record");
                Assert.That(removedRow.IsDeleted, Is.False, "the existing membership and its history are intact");
                Assert.That(removedRow.DeletedBy, Is.Null);
                Assert.That(audit, Is.Empty);
            }
        }
        finally
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await using var clean = new GroupsDbContext(ownerOptions);
            await clean.GroupMembers.IgnoreQueryFilters().Where(m => m.Group.CourseId == world.Course).ExecuteDeleteAsync(cleanup.Token);
            await clean.Groups.IgnoreQueryFilters().Where(g => g.CourseId == world.Course).ExecuteDeleteAsync(cleanup.Token);
        }
    }

    private static DbContextOptions<GroupsDbContext> Options(string connectionString)
    {
        var builder = new DbContextOptionsBuilder<GroupsDbContext>();
        builder.UseTeamNpgsql(connectionString, GroupsDbContext.SchemaName);
        return builder.Options;
    }

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client, HttpMethod method, string path, object? body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Add("Cookie", $"{SessionCookie.Name}={TeacherToken}");
        if (body is not null)
            request.Content = JsonContent.Create(body);
        var response = await client.SendAsync(request, ct);
        await response.Content.LoadIntoBufferAsync(ct);
        return response;
    }

    private static void AssertSameDisposableDatabase(string owner, string runtime, string reader)
    {
        var o = new NpgsqlConnectionStringBuilder(owner);
        var r = new NpgsqlConnectionStringBuilder(runtime);
        var a = new NpgsqlConnectionStringBuilder(reader);
        Assert.That(o.Host, Is.EqualTo("127.0.0.1"), "a disposable loopback database only");
        Assert.That(o.Database, Does.StartWith("team21_m109_"));
        Assert.That(r.Username, Is.Not.EqualTo(o.Username));
        Assert.That(a.Username, Is.Not.EqualTo(r.Username).And.Not.EqualTo(o.Username));
        foreach (var connection in new[] { r, a })
            Assert.That((connection.Host, connection.Port, connection.Database), Is.EqualTo((o.Host, o.Port, o.Database)),
                "Groups and Audit in the same physical database");
    }

    private static async Task GrantAsync(string owner, string runtime, string reader, bool canInsertAudit, CancellationToken ct)
    {
        using var identifiers = new NpgsqlCommandBuilder();
        var rt = identifiers.QuoteIdentifier(new NpgsqlConnectionStringBuilder(runtime).Username!);
        var rd = identifiers.QuoteIdentifier(new NpgsqlConnectionStringBuilder(reader).Username!);
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(ct);
        await using var grants = new NpgsqlCommand($"""
            GRANT USAGE ON SCHEMA groups, audit TO {rt};
            GRANT SELECT, INSERT ON TABLE groups."Groups", groups."GroupMembers" TO {rt};
            GRANT UPDATE ("IsDeleted", "DeletedAt", "DeletedBy", "UpdatedAt", "UpdatedBy") ON TABLE groups."GroupMembers" TO {rt};
            GRANT SELECT ON TABLE audit.audit_events TO {rt};
            GRANT USAGE ON SCHEMA audit TO {rd};
            GRANT SELECT ON TABLE audit.audit_events TO {rd};
            """, connection);
        await grants.ExecuteNonQueryAsync(ct);
        if (canInsertAudit)
        {
            await using var insert = new NpgsqlCommand($"GRANT INSERT ON TABLE audit.audit_events TO {rt}", connection);
            await insert.ExecuteNonQueryAsync(ct);
        }
    }

    // The runtime role is no owner, has no DDL and cannot change or remove Audit history
    private static async Task AssertRuntimePrivilegesAsync(string runtime, bool canInsertAudit, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(runtime);
        await connection.OpenAsync(ct);
        await using var check = new NpgsqlCommand("""
            SELECT NOT (r.rolsuper OR r.rolcreatedb OR r.rolcreaterole OR r.rolreplication OR r.rolbypassrls)
                AND d.datdba <> r.oid
                AND NOT EXISTS (
                    SELECT 1 FROM pg_namespace n LEFT JOIN pg_class c ON c.relnamespace = n.oid
                    WHERE n.nspname IN ('groups', 'audit') AND (n.nspowner = r.oid OR c.relowner = r.oid))
                AND NOT has_database_privilege(current_database(), 'CREATE')
                AND NOT has_schema_privilege('groups', 'CREATE')
                AND NOT has_schema_privilege('audit', 'CREATE')
                AND has_table_privilege('audit.audit_events', 'SELECT')
                AND NOT has_table_privilege('audit.audit_events', 'UPDATE,DELETE,TRUNCATE,REFERENCES,TRIGGER')
                AND has_table_privilege('audit.audit_events', 'INSERT') = @can_insert
                AND NOT has_table_privilege('groups."GroupMembers"', 'DELETE,TRUNCATE')
                AND NOT has_table_privilege('groups."Groups"', 'UPDATE,DELETE,TRUNCATE')
            FROM pg_roles r JOIN pg_database d ON d.datname = current_database()
            WHERE r.rolname = current_user
            """, connection);
        check.Parameters.AddWithValue("can_insert", canInsertAudit);
        Assert.That(await check.ExecuteScalarAsync(ct), Is.EqualTo(true));

        foreach (var sql in new[]
        {
            "UPDATE audit.audit_events SET outcome = 'Success' WHERE false",
            "DELETE FROM audit.audit_events WHERE false",
            "TRUNCATE audit.audit_events",
            "CREATE TABLE groups.bl_sh_01_ddl_probe (id integer)"
        })
        {
            await using var transaction = await connection.BeginTransactionAsync(ct);
            await using var command = new NpgsqlCommand(sql, connection, transaction);
            var error = Assert.ThrowsAsync<PostgresException>(async () => await command.ExecuteNonQueryAsync(ct));
            Assert.That(error?.SqlState, Is.EqualTo(PostgresErrorCodes.InsufficientPrivilege), sql);
        }
    }

    private sealed class Host(World world, DbContextOptions<GroupsDbContext> runtime) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureLogging(logging => logging.ClearProviders());
            builder.ConfigureTestServices(services =>
            {
                // Stores and other teams' inputs only; session, CSRF, Access, GroupService and the central
                // TransactionalGroupAudit with its PostgreSQL writer stay real
                services.Replace(ServiceDescriptor.Scoped<PlatformIdentityDbContext>(_ => new PlatformIdentityDbContext(world.Identity)));
                services.Replace(ServiceDescriptor.Scoped<IGroupsDbContext>(_ => new GroupsDbContext(runtime)));
                services.Replace(ServiceDescriptor.Singleton<IAccountStatusReader>(world));
                services.Replace(ServiceDescriptor.Singleton<ICourseMembershipReader>(world));
                services.Replace(ServiceDescriptor.Singleton<ICourseStateReader>(world));
            });
        }
    }

    private sealed class World : IAccountStatusReader, ICourseMembershipReader, ICourseStateReader
    {
        public Guid Teacher { get; } = Guid.NewGuid();
        public Guid StudentA { get; } = Guid.NewGuid();
        public Guid StudentC { get; } = Guid.NewGuid();
        public Guid Course { get; } = Guid.NewGuid();
        public Guid GroupA { get; } = Guid.NewGuid();

        public DbContextOptions<PlatformIdentityDbContext> Identity { get; } =
            new DbContextOptionsBuilder<PlatformIdentityDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;

        public async Task SeedSessionAsync()
        {
            var now = DateTimeOffset.UtcNow;
            await using var identity = new PlatformIdentityDbContext(Identity);
            identity.Accounts.Add(new UserAccount(Teacher, $"{Teacher:N}@example.invalid"));
            identity.Sessions.Add(new Session(Guid.NewGuid(), Teacher, SHA256.HashData(Encoding.UTF8.GetBytes(TeacherToken)),
                Guid.NewGuid(), AuthLevel.Active, now.AddMinutes(-1), now.AddHours(1)));
            await identity.SaveChangesAsync();
        }

        public Task<AccountStatus> GetStatusAsync(Guid accountId, CancellationToken ct = default) =>
            Task.FromResult(AccountStatus.Active);

        public Task<CourseMembership?> FindAsync(Guid accountId, Guid courseId, CancellationToken ct = default) =>
            Task.FromResult<CourseMembership?>(courseId != Course ? null
                : accountId == Teacher ? new CourseMembership(Course, CourseRole.Teacher, true, false)
                : accountId == StudentA || accountId == StudentC ? new CourseMembership(Course, CourseRole.Student, true, false)
                : null);

        public Task<CourseState?> GetStateAsync(Guid courseId, CancellationToken ct = default) =>
            Task.FromResult<CourseState?>(courseId == Course ? CourseState.Active : null);
    }
}
