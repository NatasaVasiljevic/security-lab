using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Platform.Api.Interfaces.Identity;
using Platform.Api.Services.Identity;
using Platform.Audit.Composition;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Persistence;
using Platform.Identity.Services.Sessions;
using Platform.Identity.Testing;
using Platform.Membership.Domain;
using Team21.Acc.Tests.Support;
using Platform.Membership.Infrastructure.Persistence;
using Team21.Acc.Core.Common;
using Team21.Acc.Core.Courses;
using Team21.Acc.Infrastructure.Common;
using Team21.Acc.Infrastructure.Courses.Data;

namespace Team21.Acc.Tests.Courses;

public partial class CoursePostgreSqlTests
{
    [Test]
    [Category("PostgreSql")]
    public async Task AuthoritativeAuthorizationUsesCurrentIdentityAndMembership()
    {
        if (ReadTestConnectionString() is not { } connectionString)
            return;

        AssertNamedLoopbackDatabase(connectionString);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var ct = deadline.Token;
        using var factory = CreateAuthorizationHost(connectionString);
        using var client = factory.CreateCsrfClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            HandleCookies = false
        });
        await using var scope = factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var identity = services.GetRequiredService<PlatformIdentityDbContext>();
        var courses = services.GetRequiredService<CoursesDbContext>();
        var membershipFactory = services.GetRequiredService<IDbContextFactory<MembershipDbContext>>();
        await using var memberships = await membershipFactory.CreateDbContextAsync(ct);
        foreach (var db in new DbContext[] { identity, courses, memberships })
        {
            Assert.That(db.Database.GetConnectionString() == connectionString, Is.True,
                "All three stores must use the explicitly supplied test database.");
            await db.Database.MigrateAsync(ct);
        }
        await AuditPersistenceExtensions.MigrateAuditDatabaseAsync(connectionString, ct);

        var admin = NewAccount(AccountRole.Administrator);
        var teacher = NewAccount();
        var assistant = NewAccount();
        var student = NewAccount();
        var accountIds = new[] { admin.Id, teacher.Id, assistant.Id, student.Id };
        var assignedCourse = NewCourse(admin.Id);
        var otherCourse = NewCourse(admin.Id);
        var now = DateTimeOffset.UtcNow;
        var studentMembership = MembershipTestData.Enroll(assignedCourse.Id, student.Id, MemberRole.Student, admin.Id, now);

        try
        {
            identity.Accounts.AddRange(admin, teacher, assistant, student);
            await identity.SaveChangesAsync(ct);
            courses.Courses.AddRange(assignedCourse, otherCourse);
            await courses.SaveChangesAsync(ct);
            memberships.CourseMembers.AddRange(
                studentMembership,
                MembershipTestData.Enroll(assignedCourse.Id, assistant.Id, MemberRole.Assistant, admin.Id, now),
                MembershipTestData.Enroll(assignedCourse.Id, teacher.Id, MemberRole.Teacher, admin.Id, now));
            await memberships.SaveChangesAsync(ct);

            var sessions = services.GetRequiredService<ISessionCreator>();
            var adminToken = await IssueTokenAsync(sessions, admin.Id, ct);
            var teacherToken = await IssueTokenAsync(sessions, teacher.Id, ct);
            var assistantToken = await IssueTokenAsync(sessions, assistant.Id, ct);
            var studentToken = await IssueTokenAsync(sessions, student.Id, ct);
            var assignedPath = $"/api/courses/{assignedCourse.Id}";
            var otherPath = $"/api/courses/{otherCourse.Id}";

            await AssertCreateAsync(adminToken, HttpStatusCode.Created);
            await AssertCreateAsync(teacherToken, HttpStatusCode.Forbidden);
            await AssertStatusAsync(HttpMethod.Get, assignedPath, adminToken, HttpStatusCode.NotFound);
            await AssertStatusAsync(HttpMethod.Post, $"{assignedPath}/archive", adminToken, HttpStatusCode.NotFound);
            await AssertStatusAsync(HttpMethod.Get, otherPath, teacherToken, HttpStatusCode.NotFound);
            await AssertStatusAsync(HttpMethod.Post, $"{otherPath}/archive", teacherToken, HttpStatusCode.NotFound);

            foreach (var token in new[] { studentToken, assistantToken, teacherToken })
            {
                await AssertStatusAsync(HttpMethod.Get, assignedPath, token, HttpStatusCode.OK);
                using var list = await SendAsync(HttpMethod.Get, "/api/courses", token);
                Assert.That(list.StatusCode, Is.EqualTo(HttpStatusCode.OK));
                var visible = await list.Content.ReadFromJsonAsync<CourseDto[]>(ct);
                Assert.That(visible?.Select(course => course.Id), Is.EqualTo(new[] { assignedCourse.Id }));
            }

            await AssertStatusAsync(HttpMethod.Post, $"{assignedPath}/archive", studentToken, HttpStatusCode.NotFound);
            await AssertStatusAsync(HttpMethod.Post, $"{assignedPath}/archive", assistantToken, HttpStatusCode.NotFound);
            await AssertStatusAsync(HttpMethod.Post, $"{assignedPath}/archive", teacherToken, HttpStatusCode.NoContent);
            var status = await courses.Courses.Where(course => course.Id == assignedCourse.Id)
                .Select(course => course.Status).SingleAsync(ct);
            Assert.That(status, Is.EqualTo(CourseStatus.Archived));
            await AssertStatusAsync(HttpMethod.Get, assignedPath, studentToken, HttpStatusCode.OK);

            Assert.That(studentMembership.Leave(admin.Id, DateTimeOffset.UtcNow).IsSuccess, Is.True);
            await memberships.SaveChangesAsync(ct);
            await AssertStatusAsync(HttpMethod.Get, assignedPath, studentToken, HttpStatusCode.NotFound);
            using var formerMemberList = await SendAsync(HttpMethod.Get, "/api/courses", studentToken);
            Assert.That(formerMemberList.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(await formerMemberList.Content.ReadFromJsonAsync<CourseDto[]>(ct), Is.Empty);

            admin.Status = AccountStatus.Blocked;
            teacher.Status = AccountStatus.Archived;
            await identity.SaveChangesAsync(ct);
            var authorization = services.GetRequiredService<ICourseAuthorization>();
            var blocked = await authorization.CanCreateAsync(admin.Id, ct);
            Assert.That(blocked.IsSuccess, Is.True);
            Assert.That(blocked.Value, Is.False);
            await AssertStatusAsync(HttpMethod.Get, assignedPath, teacherToken, HttpStatusCode.Unauthorized);
        }
        finally
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await memberships.CourseMembers.Where(member => accountIds.Contains(member.AccountId))
                .ExecuteDeleteAsync(cleanup.Token);
            await courses.Courses.IgnoreQueryFilters().Where(course => accountIds.Contains(course.CreatedBy))
                .ExecuteDeleteAsync(cleanup.Token);
            // The Identity foreign key removes the sessions of these synthetic accounts.
            await identity.Accounts.Where(account => accountIds.Contains(account.Id)).ExecuteDeleteAsync(cleanup.Token);
        }

        async Task AssertCreateAsync(string token, HttpStatusCode expected)
        {
            using var response = await SendAsync(HttpMethod.Post, "/api/courses", token,
                new CreateCourseRequest(Guid.NewGuid().ToString("N"), "PostgreSQL authorization", null));
            Assert.That(response.StatusCode, Is.EqualTo(expected));
        }

        async Task AssertStatusAsync(HttpMethod method, string path, string token, HttpStatusCode expected)
        {
            using var response = await SendAsync(method, path, token);
            Assert.That(response.StatusCode, Is.EqualTo(expected), $"{method} {path}");
        }

        async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string token, object? body = null)
        {
            using var request = new HttpRequestMessage(method, path);
            request.Headers.Add("Cookie", $"{SessionCookie.Name}={token}");
            if (body is not null)
                request.Content = JsonContent.Create(body);
            return await client.SendAsync(request, ct);
        }
    }

    [Test]
    [Category("PostgreSql")]
    public async Task AuthorizationReportsUnavailableWhenPostgreSqlSourcesAreUnavailable()
    {
        if (ReadTestConnectionString() is not { } connectionString)
            return;

        AssertNamedLoopbackDatabase(connectionString);
        var unavailable = new NpgsqlConnectionStringBuilder(connectionString)
        {
            Database = $"missing_{Guid.NewGuid():N}",
            Timeout = 5
        };
        using var factory = CreateAuthorizationHost(unavailable.ConnectionString);
        await using var scope = factory.Services.CreateAsyncScope();
        var authorization = scope.ServiceProvider.GetRequiredService<ICourseAuthorization>();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var accountId = Guid.NewGuid();
        var courseId = Guid.NewGuid();

        Assert.That((await authorization.CanCreateAsync(accountId, deadline.Token)).Error?.Type,
            Is.EqualTo(ErrorType.Unavailable));
        Assert.That((await authorization.CanViewAsync(accountId, courseId, deadline.Token)).Error?.Type,
            Is.EqualTo(ErrorType.Unavailable));
        Assert.That((await authorization.CanArchiveAsync(accountId, courseId, deadline.Token)).Error?.Type,
            Is.EqualTo(ErrorType.Unavailable));
    }

    private static WebApplicationFactory<Program> CreateAuthorizationHost(string connectionString) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("ConnectionStrings:Identity", connectionString);
            builder.UseSetting("ConnectionStrings:Membership", connectionString);
            builder.UseSetting("ConnectionStrings:Audit", connectionString);
            builder.UseSetting($"ConnectionStrings:{TeamDbContextRegistration.ConnectionStringName}", connectionString);
            builder.ConfigureLogging(logging => logging.ClearProviders());
        });

    private static void AssertNamedLoopbackDatabase(string connectionString)
    {
        var target = new NpgsqlConnectionStringBuilder(connectionString);
        Assert.That(target.Host == "127.0.0.1" && !string.IsNullOrEmpty(target.Database), Is.True,
            "Authorization tests require a named, disposable loopback PostgreSQL database.");
    }

    private static UserAccount NewAccount(AccountRole role = AccountRole.Student)
    {
        var id = Guid.NewGuid();
        return new UserAccount(id, $"{id:N}@example.invalid", role: role);
    }

    private static Course NewCourse(Guid creatorId) =>
        CourseFixture.Create(Guid.NewGuid().ToString("N").ToUpperInvariant(), "PostgreSQL authorization", null, creatorId);

    private static async Task<string> IssueTokenAsync(ISessionCreator sessions, Guid userId, CancellationToken ct)
    {
        var session = (await sessions.CreateAsync(userId, AuthLevel.Active, ct)).Session;
        Assert.That(session, Is.Not.Null);
        return session!.Token;
    }
}
