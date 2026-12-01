using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Platform.Api.Interfaces.Identity;
using Platform.Api.Services.Identity;
using Platform.Audit.Composition;
using Platform.Audit.Contracts;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Persistence;
using Platform.Identity.Testing;
using Platform.Membership.Domain;
using Platform.Membership.Infrastructure.Persistence;
using Team21.Acc.Core.Courses;
using Team21.Acc.Infrastructure.Common;
using Team21.Acc.Infrastructure.Courses.Data;

namespace Team21.Acc.Tests.Courses;

public partial class CoursePostgreSqlTests
{
    [Test]
    [Category("PostgreSql")]
    public Task CourseChangesAndAuditCommitExactlyOnce() => VerifyCourseAuditAsync(auditFails: false);

    [Test]
    [Category("PostgreSql")]
    public Task CourseChangesRollBackWhenAuditDoesNotConfirmWrite() => VerifyCourseAuditAsync(auditFails: true);

    [Test]
    [Category("PostgreSql")]
    public Task CourseCommitFailureBeforeCommitReturnsUnavailable() =>
        VerifyCourseAuditAsync(auditFails: false, new CommitFailureInterceptor(afterCommit: false));

    [Test]
    [Category("PostgreSql")]
    public Task CourseCommitFailureAfterCommitReturnsUnavailableWithoutRetrying() =>
        VerifyCourseAuditAsync(auditFails: false, new CommitFailureInterceptor(afterCommit: true));

    [TestCase(true)]
    [TestCase(false)]
    [Category("LeastPrivilegeAuditPostgreSql")]
    public Task CourseAuditEnforcesLeastPrivilege(bool canInsertAudit)
    {
        var courseConnection = Environment.GetEnvironmentVariable(canInsertAudit
            ? "TEAM21_ACC_TEST_AUDIT_RUNTIME"
            : "TEAM21_ACC_TEST_AUDIT_NO_INSERT");
        var auditConnection = Environment.GetEnvironmentVariable("TEAM21_ACC_TEST_AUDIT_READER");
        if (string.IsNullOrWhiteSpace(courseConnection) || string.IsNullOrWhiteSpace(auditConnection))
        {
            Assert.Ignore("Configure the restricted runtime and Audit connections for the disposable PostgreSQL database.");
            return Task.CompletedTask;
        }

        return VerifyCourseAuditAsync(auditFails: false,
            roles: new AuditTestRoles(courseConnection, auditConnection, canInsertAudit));
    }

    private static async Task VerifyCourseAuditAsync(
        bool auditFails, CommitFailureInterceptor? commitFailure = null, AuditTestRoles? roles = null)
    {
        if (ReadTestConnectionString() is not { } connectionString)
            return;

        AssertNamedLoopbackDatabase(connectionString);
        var courseConnection = roles?.Runtime ?? connectionString;
        var auditConnection = roles?.Reader ?? connectionString;
        if (roles is not null)
            roles.AssertSameDisposableDatabase(connectionString);

        var auditInsertDenied = roles is { CanInsertAudit: false };
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var ct = deadline.Token;
        using var host = CreateAuthorizationHost(connectionString);
        var failureWriter = new UnconfirmedCourseAuditWriter();
        using var factory = host.WithWebHostBuilder(builder =>
        {
            if (roles is not null)
            {
                builder.UseSetting($"ConnectionStrings:{TeamDbContextRegistration.ConnectionStringName}", courseConnection);
                builder.UseSetting("ConnectionStrings:Audit", auditConnection);
            }

            if (auditFails)
                builder.ConfigureTestServices(services =>
                    services.Replace(ServiceDescriptor.Singleton<ITransactionalAuditWriter>(failureWriter)));

            if (commitFailure is not null)
                builder.ConfigureTestServices(services =>
                    services.Replace(ServiceDescriptor.Scoped<ICoursesDbContext>(_ =>
                        new CoursesDbContext(new DbContextOptionsBuilder<CoursesDbContext>(CreateOptions(connectionString))
                            .AddInterceptors(commitFailure).Options))));
        });
        using var client = factory.CreateCsrfClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            HandleCookies = false
        });

        await using var scope = factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var identity = services.GetRequiredService<PlatformIdentityDbContext>();
        Assert.That(new NpgsqlConnectionStringBuilder(
            services.GetRequiredService<CoursesDbContext>().Database.GetConnectionString()).Username,
            Is.EqualTo(new NpgsqlConnectionStringBuilder(courseConnection).Username));
        await using var courses = new CoursesDbContext(CreateOptions(connectionString));
        var membershipContexts = services.GetRequiredService<IDbContextFactory<MembershipDbContext>>();
        await using var memberships = await membershipContexts.CreateDbContextAsync(ct);
        foreach (var context in new DbContext[] { identity, courses, memberships })
        {
            Assert.That(context.Database.GetConnectionString() == connectionString, Is.True);
            await context.Database.MigrateAsync(ct);
        }
        await AuditPersistenceExtensions.MigrateAuditDatabaseAsync(connectionString, ct);
        if (roles is not null)
        {
            await roles.GrantTablePrivilegesAsync(connectionString, ct);
            await roles.AssertPrivilegesAsync(ct);
        }

        var adminId = Guid.NewGuid();
        var teacherId = Guid.NewGuid();
        var accountIds = new[] { adminId, teacherId };
        var code = Guid.NewGuid().ToString("N").ToUpperInvariant();
        var existing = new Course(Guid.NewGuid().ToString("N"), "Course to archive", null, adminId);
        var membership = CourseMember.Enroll(existing.Id, teacherId, MemberRole.Teacher, adminId, DateTimeOffset.UtcNow);
        var request = new CreateCourseRequest(code, "Course to create", null);
        var archivePath = $"/api/courses/{existing.Id}/archive";

        try
        {
            identity.Accounts.AddRange(
                new UserAccount(adminId, $"{adminId:N}@example.invalid", role: AccountRole.Administrator),
                new UserAccount(teacherId, $"{teacherId:N}@example.invalid"));
            await identity.SaveChangesAsync(ct);
            courses.Courses.Add(existing);
            await courses.SaveChangesAsync(ct);
            memberships.CourseMembers.Add(membership);
            await memberships.SaveChangesAsync(ct);

            var sessions = services.GetRequiredService<ISessionCreator>();
            var adminToken = await IssueTokenAsync(sessions, adminId, ct);
            var teacherToken = await IssueTokenAsync(sessions, teacherId, ct);
            using var create = await PostAsync("/api/courses", adminToken, request);
            using var archive = await PostAsync(archivePath, teacherToken);

            if (auditFails || auditInsertDenied || commitFailure is not null)
            {
                await AssertUnavailableAsync(create, ct);
                await AssertUnavailableAsync(archive, ct);
                if (auditFails)
                    Assert.That(failureWriter.RecordedCount, Is.EqualTo(2),
                        "The real writer appended both records before the test reported an Audit failure.");
                if (commitFailure is not null)
                    Assert.That(commitFailure.Attempts, Is.EqualTo(2), "Each request attempts the commit once.");
            }
            else
            {
                Assert.That(create.StatusCode, Is.EqualTo(HttpStatusCode.Created));
                Assert.That(archive.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
                using var duplicateCreate = await PostAsync("/api/courses", adminToken, request);
                using var repeatArchive = await PostAsync(archivePath, teacherToken);
                using var deniedCreate = await PostAsync("/api/courses", teacherToken, request);
                Assert.That(duplicateCreate.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
                Assert.That(repeatArchive.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
                Assert.That(deniedCreate.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));

                var created = await create.Content.ReadFromJsonAsync<CourseDto>(ct);
                Assert.That(created, Is.Not.Null);
                var audit = await ReadCourseAuditAsync(auditConnection, accountIds, ct);
                Assert.That(audit, Is.EquivalentTo(new[]
                {
                    new CourseAuditRecord("course.created", "Success", adminId, created!.Id, "Course",
                        created.Id.ToString("D"), CorrelationOf(create), null, null),
                    new CourseAuditRecord("course.archived", "Success", teacherId, existing.Id, "Course",
                        existing.Id.ToString("D"), CorrelationOf(archive), null, null),
                    new CourseAuditRecord("access.denied", "Denied", teacherId, null, null,
                        null, CorrelationOf(deniedCreate), "course.create", "policy_denied")
                }));
            }

            // Read from separate connections after the HTTP transaction has completed.
            await using var read = new CoursesDbContext(CreateOptions(courseConnection));
            var createdCourse = await read.Courses.SingleOrDefaultAsync(course => course.Code == code, ct);
            var expectPersisted = !auditFails && !auditInsertDenied && (commitFailure is null || commitFailure.AfterCommit);
            Assert.That(createdCourse is not null, Is.EqualTo(expectPersisted));
            var stored = await read.Courses.SingleAsync(course => course.Id == existing.Id, ct);
            Assert.That(stored.Status, Is.EqualTo(expectPersisted ? CourseStatus.Archived : CourseStatus.Active));
            Assert.That(stored.ArchivedBy, Is.EqualTo(expectPersisted ? teacherId : (Guid?)null));
            if (!expectPersisted)
                Assert.That(await ReadCourseAuditAsync(auditConnection, accountIds, ct), Is.Empty);
            if (commitFailure is { AfterCommit: true } && createdCourse is not null)
                Assert.That(await ReadCourseAuditAsync(auditConnection, accountIds, ct), Is.EquivalentTo(new[]
                {
                    new CourseAuditRecord("course.created", "Success", adminId, createdCourse.Id, "Course",
                        createdCourse.Id.ToString("D"), CorrelationOf(create), null, null),
                    new CourseAuditRecord("course.archived", "Success", teacherId, existing.Id, "Course",
                        existing.Id.ToString("D"), CorrelationOf(archive), null, null)
                }));
        }
        finally
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await memberships.CourseMembers.Where(member => member.Id == membership.Id).ExecuteDeleteAsync(cleanup.Token);
            await courses.Courses.IgnoreQueryFilters().Where(course => course.Id == existing.Id || course.Code == code)
                .ExecuteDeleteAsync(cleanup.Token);
            await identity.Accounts.Where(account => accountIds.Contains(account.Id)).ExecuteDeleteAsync(cleanup.Token);
        }

        async Task<HttpResponseMessage> PostAsync(string path, string token, object? payload = null)
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, path);
            message.Headers.Add("Cookie", $"{SessionCookie.Name}={token}");
            message.Headers.Add("X-Correlation-ID", "client-supplied");
            if (payload is not null)
                message.Content = JsonContent.Create(payload);
            return await client.SendAsync(message, ct);
        }
    }

    private static async Task AssertUnavailableAsync(HttpResponseMessage response, CancellationToken ct)
    {
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
        var problem = await response.Content.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>(ct);
        Assert.That(problem?["errorType"]?.GetValue<string>(), Is.EqualTo("Unavailable"));
    }

    private static string CorrelationOf(HttpResponseMessage response)
    {
        var id = response.Headers.GetValues("X-Correlation-ID").Single();
        Assert.That(id, Is.Not.EqualTo("client-supplied"));
        return id;
    }

    private static async Task<List<CourseAuditRecord>> ReadCourseAuditAsync(
        string connectionString, Guid[] accountIds, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand("""
            SELECT event_type, outcome, actor_id, course_id, resource_type, resource_id, correlation_id,
                   details ->> 'action', details ->> 'denialReason'
            FROM audit.audit_events
            WHERE actor_id = ANY(@actors)
              AND event_type IN ('course.created', 'course.archived', 'access.denied')
            """, connection);
        command.Parameters.AddWithValue("actors", accountIds);
        await using var reader = await command.ExecuteReaderAsync(ct);
        var records = new List<CourseAuditRecord>();
        while (await reader.ReadAsync(ct))
        {
            records.Add(new CourseAuditRecord(reader.GetString(0), reader.GetString(1), reader.GetGuid(2),
                reader.IsDBNull(3) ? null : reader.GetGuid(3), Text(4), Text(5), reader.GetString(6), Text(7), Text(8)));
        }
        return records;

        string? Text(int index) => reader.IsDBNull(index) ? null : reader.GetString(index);
    }

    private sealed record CourseAuditRecord(string Event, string Outcome, Guid Actor, Guid? Course,
        string? ResourceType, string? Resource, string Correlation, string? Action, string? DenialReason);

    private sealed record AuditTestRoles(string Runtime, string Reader, bool CanInsertAudit)
    {
        public void AssertSameDisposableDatabase(string migrationConnection)
        {
            var owner = new NpgsqlConnectionStringBuilder(migrationConnection);
            var runtime = new NpgsqlConnectionStringBuilder(Runtime);
            var reader = new NpgsqlConnectionStringBuilder(Reader);
            Assert.That(owner.Database, Does.StartWith("team21_m109_"));
            Assert.That(runtime.Username, Is.Not.EqualTo(owner.Username));
            Assert.That(reader.Username, Is.Not.EqualTo(runtime.Username).And.Not.EqualTo(owner.Username));
            foreach (var connection in new[] { runtime, reader })
            {
                Assert.That((connection.Host, connection.Port, connection.Database),
                    Is.EqualTo((owner.Host, owner.Port, owner.Database)));
            }
        }

        public async Task GrantTablePrivilegesAsync(string migrationConnection, CancellationToken ct)
        {
            using var identifiers = new NpgsqlCommandBuilder();
            var runtime = identifiers.QuoteIdentifier(new NpgsqlConnectionStringBuilder(Runtime).Username!);
            var reader = identifiers.QuoteIdentifier(new NpgsqlConnectionStringBuilder(Reader).Username!);
            await using var owner = new NpgsqlConnection(migrationConnection);
            await owner.OpenAsync(ct);
            await using var grants = new NpgsqlCommand($"""
                GRANT USAGE ON SCHEMA courses, audit TO {runtime};
                GRANT SELECT, INSERT ON TABLE courses."Courses" TO {runtime};
                GRANT UPDATE ("Status", "ArchivedAt", "ArchivedBy", "UpdatedAt", "UpdatedBy")
                    ON TABLE courses."Courses" TO {runtime};
                GRANT SELECT ON TABLE audit.audit_events TO {runtime};
                GRANT USAGE ON SCHEMA audit TO {reader};
                GRANT SELECT, INSERT ON TABLE audit.audit_events TO {reader};
                """, owner);
            await grants.ExecuteNonQueryAsync(ct);
            if (CanInsertAudit)
            {
                await using var insert = new NpgsqlCommand(
                    $"GRANT INSERT ON TABLE audit.audit_events TO {runtime}", owner);
                await insert.ExecuteNonQueryAsync(ct);
            }
        }

        public async Task AssertPrivilegesAsync(CancellationToken ct)
        {
            await using var runtime = new NpgsqlConnection(Runtime);
            await runtime.OpenAsync(ct);
            await using var permissions = new NpgsqlCommand("""
                SELECT NOT (r.rolsuper OR r.rolinherit OR r.rolcreatedb OR r.rolcreaterole
                            OR r.rolreplication OR r.rolbypassrls)
                    AND NOT EXISTS (SELECT 1 FROM pg_auth_members WHERE member = r.oid)
                    AND d.datdba <> r.oid
                    AND NOT EXISTS (
                        SELECT 1 FROM pg_namespace n
                        LEFT JOIN pg_class c ON c.relnamespace = n.oid
                        WHERE n.nspname IN ('courses', 'audit') AND (n.nspowner = r.oid OR c.relowner = r.oid))
                    AND has_database_privilege(current_database(), 'CONNECT')
                    AND NOT has_database_privilege(current_database(), 'CREATE,TEMPORARY')
                    AND has_schema_privilege('audit', 'USAGE')
                    AND NOT has_schema_privilege('audit', 'CREATE')
                    AND NOT has_schema_privilege('courses', 'CREATE')
                    AND has_table_privilege('audit.audit_events', 'SELECT')
                    AND NOT has_table_privilege('audit.audit_events', 'UPDATE,DELETE,TRUNCATE,REFERENCES,TRIGGER')
                    AND NOT has_any_column_privilege('audit.audit_events', 'UPDATE,REFERENCES')
                    AND has_table_privilege('audit.audit_events', 'INSERT') = @can_insert
                FROM pg_roles r JOIN pg_database d ON d.datname = current_database()
                WHERE r.rolname = current_user
                """, runtime);
            permissions.Parameters.AddWithValue("can_insert", CanInsertAudit);
            Assert.That(await permissions.ExecuteScalarAsync(ct), Is.EqualTo(true));

            foreach (var sql in new[]
            {
                "UPDATE audit.audit_events SET outcome = 'Success' WHERE false",
                "DELETE FROM audit.audit_events WHERE false",
                "TRUNCATE audit.audit_events"
            })
            {
                await using var transaction = await runtime.BeginTransactionAsync(ct);
                await using var command = new NpgsqlCommand(sql, runtime, transaction);
                var error = Assert.ThrowsAsync<PostgresException>(async () => await command.ExecuteNonQueryAsync(ct));
                Assert.That(error?.SqlState, Is.EqualTo(PostgresErrorCodes.InsufficientPrivilege));
            }
        }
    }

    private sealed class CommitFailureInterceptor(bool afterCommit) : DbTransactionInterceptor
    {
        public bool AfterCommit { get; } = afterCommit;
        public int Attempts { get; private set; }

        public override ValueTask<InterceptionResult> TransactionCommittingAsync(
            DbTransaction transaction, TransactionEventData eventData, InterceptionResult result,
            CancellationToken cancellationToken = default)
        {
            Attempts++;
            return AfterCommit
                ? ValueTask.FromResult(result)
                : ValueTask.FromException<InterceptionResult>(new TimeoutException("Commit did not start."));
        }

        public override Task TransactionCommittedAsync(
            DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default) =>
            AfterCommit ? Task.FromException(new TimeoutException("Commit was not acknowledged.")) : Task.CompletedTask;
    }

    private sealed class UnconfirmedCourseAuditWriter : ITransactionalAuditWriter
    {
        private readonly PostgresTransactionalAuditWriter _writer = new(TimeProvider.System);
        public int RecordedCount { get; private set; }

        public async ValueTask<AuditWriteResult> WriteAsync(
            AuditEventDraft draft, AuditContext context, DbTransaction transaction, CancellationToken ct = default)
        {
            var result = await _writer.WriteAsync(draft, context, transaction, ct);
            if (result.IsRecorded)
                RecordedCount++;
            return AuditWriteResult.Unavailable();
        }
    }
}
