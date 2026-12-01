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

    private static async Task VerifyCourseAuditAsync(bool auditFails, CommitFailureInterceptor? commitFailure = null)
    {
        if (ReadTestConnectionString() is not { } connectionString)
            return;

        AssertNamedLoopbackDatabase(connectionString);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var ct = deadline.Token;
        using var host = CreateAuthorizationHost(connectionString);
        var failureWriter = new UnconfirmedCourseAuditWriter();
        using var factory = host.WithWebHostBuilder(builder =>
        {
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
        var courses = services.GetRequiredService<CoursesDbContext>();
        var membershipContexts = services.GetRequiredService<IDbContextFactory<MembershipDbContext>>();
        await using var memberships = await membershipContexts.CreateDbContextAsync(ct);
        foreach (var context in new DbContext[] { identity, courses, memberships })
        {
            Assert.That(context.Database.GetConnectionString() == connectionString, Is.True);
            await context.Database.MigrateAsync(ct);
        }
        await AuditPersistenceExtensions.MigrateAuditDatabaseAsync(connectionString, ct);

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

            if (auditFails || commitFailure is not null)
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
                var audit = await ReadCourseAuditAsync(connectionString, accountIds, ct);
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
            await using var read = new CoursesDbContext(CreateOptions(connectionString));
            var createdCourse = await read.Courses.SingleOrDefaultAsync(course => course.Code == code, ct);
            var expectPersisted = !auditFails && (commitFailure is null || commitFailure.AfterCommit);
            Assert.That(createdCourse is not null, Is.EqualTo(expectPersisted));
            var stored = await read.Courses.SingleAsync(course => course.Id == existing.Id, ct);
            Assert.That(stored.Status, Is.EqualTo(expectPersisted ? CourseStatus.Archived : CourseStatus.Active));
            Assert.That(stored.ArchivedBy, Is.EqualTo(expectPersisted ? teacherId : (Guid?)null));
            if (!expectPersisted)
                Assert.That(await ReadCourseAuditAsync(connectionString, accountIds, ct), Is.Empty);
            if (commitFailure is { AfterCommit: true } && createdCourse is not null)
                Assert.That(await ReadCourseAuditAsync(connectionString, accountIds, ct), Is.EquivalentTo(new[]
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
