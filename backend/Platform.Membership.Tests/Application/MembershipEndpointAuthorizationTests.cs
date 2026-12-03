
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Platform.Api.Contracts.Identity;
using Platform.Api.Interfaces.Identity;
using Platform.Api.Models.Identity;
using Platform.Api.Services.Identity;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Models.Sessions;
using Platform.Identity.Services.Sessions;
using Platform.Membership.Application;
using Platform.Membership.Domain;
using Platform.Membership.Tests.Testing;
using Platform.Membership.Infrastructure.Courses;
using Platform.Access.Domain.Enums;
using Platform.Membership.Contracts;
using Platform.Access.Middleware;

namespace Platform.Membership.Tests.Application;

[TestFixture]
public sealed class MembershipEndpointAuthorizationTests
{
    [TestCase(AddMemberResult.CourseArchived, HttpStatusCode.Conflict)]
    [TestCase(AddMemberResult.CourseNotFound, HttpStatusCode.NotFound)]
    [TestCase(AddMemberResult.Unavailable, HttpStatusCode.ServiceUnavailable)]
    [TestCase(AddMemberResult.Failed, HttpStatusCode.InternalServerError)]
    public async Task Locked_course_result_preserves_the_HTTP_contract(
        AddMemberResult addResult, HttpStatusCode expected)
    {
        var teacherId = Guid.NewGuid();
        var store = new InMemoryMembershipStore { ForcedAddResult = addResult };
        store.Seed(CourseId, teacherId, MemberRole.Teacher);
        using var factory = new ApiFactory("Development", teacherId, store);
        using var response = await factory.EnrollWithSessionAsync(StudentId);

        Assert.That(response.StatusCode, Is.EqualTo(expected));
        Assert.That(store.All, Has.Count.EqualTo(1));
        Assert.That(store.AuditContexts, Is.Empty);
    }

    private static readonly Guid CourseId = DevelopmentCourses.SecurityLab;

    private static readonly Guid StudentId =
        Guid.Parse("22222222-2222-2222-2222-222222222222");

    private static readonly Guid OtherStudentId =
        Guid.Parse("33333333-3333-3333-3333-333333333333");

    private sealed class FixtureCourseReader : ICourseReader
    {
        public ValueTask<ReadResult<CourseInfo>> FindAsync(Guid courseId, CancellationToken cancellationToken = default)
        {
            if (cancellationToken.IsCancellationRequested)
                return ValueTask.FromCanceled<ReadResult<CourseInfo>>(cancellationToken);

            return ValueTask.FromResult(courseId == CourseId
                ? ReadResult<CourseInfo>.Found(new CourseInfo(CourseId, IsArchived: false))
                : ReadResult<CourseInfo>.NotFound);
        }
    }

    private sealed class FixtureSessions(string token, ValidateSession session) : ISessionManager
    {
        public Task<ValidateSession?> ValidateAsync(string candidate, CancellationToken ct = default) =>
            ct.IsCancellationRequested
                ? Task.FromCanceled<ValidateSession?>(ct)
                : Task.FromResult<ValidateSession?>(candidate == token ? session : null);

        public Task<int> RevokeAllForUser(Guid userId, string reason, CancellationToken ct = default) =>
            Task.FromResult(0);

        public Task<bool> RevokeSession(Guid ownerUserId, Guid sessionHandle, CancellationToken ct = default) =>
            Task.FromResult(false);

        public Task<IReadOnlyList<SessionInfo>> ListForUser(Guid userId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SessionInfo>>([]);
    }

    private sealed class ApiFactory(
        string environment,
        Guid? callerId,
        InMemoryMembershipStore store,
        Guid? adminId = null)
        : WebApplicationFactory<Program>
    {
        private readonly string _sessionToken = Guid.NewGuid().ToString("N");

        public async Task<HttpResponseMessage> EnrollWithSessionAsync(Guid accountId)
        {
            using var client = CreateClient(new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                HandleCookies = false
            });
            var sessionCookie = $"{SessionCookie.Name}={_sessionToken}";

            using var csrfRequest = new HttpRequestMessage(HttpMethod.Get, "/api/auth/csrf");
            csrfRequest.Headers.Add("Cookie", sessionCookie);
            using var csrfResponse = await client.SendAsync(csrfRequest);
            Assert.That(csrfResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            var csrf = await csrfResponse.Content.ReadFromJsonAsync<CsrfTokenResponse>();
            Assert.That(csrf?.Token, Is.Not.Null.And.Not.Empty);
            var csrfCookie = csrfResponse.Headers.GetValues("Set-Cookie")
                .Single(cookie => cookie.StartsWith(CsrfToken.CookieName + "=", StringComparison.Ordinal))
                .Split(';')[0];

            client.DefaultRequestHeaders.Add("Cookie", $"{sessionCookie}; {csrfCookie}");
            client.DefaultRequestHeaders.Add(CsrfToken.HeaderName, csrf!.Token);
            return await client.PostAsJsonAsync($"/api/courses/{CourseId}/members", new { accountId });
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment(environment);

            builder.ConfigureAppConfiguration((_, configuration) =>
            {
                configuration.AddInMemoryCollection(
                    new Dictionary<string, string?>
                    {
                        ["Identity:DevSubjectId"] = callerId?.ToString(),
            ["Identity:AdminAccountIds:0"] = adminId?.ToString(),
                        ["ConnectionStrings:Membership"] = ""
                    });
            });

            builder.ConfigureTestServices(services =>
        {
                services.RemoveAll<IMembershipStore>();
                services.AddSingleton<IMembershipStore>(store);
                services.Replace(ServiceDescriptor.Scoped<ICourseReader, FixtureCourseReader>());
                if (callerId is { } userId)
                {
                    var session = new ValidateSession(Guid.NewGuid(), userId, AuthLevel.Active);
                    services.Replace(ServiceDescriptor.Singleton<ISessionManager>(
                        new FixtureSessions(_sessionToken, session)));
                }


            // Isti pozivalac za Access middleware (RequireAccess) i za servis.
            services.RemoveAll<IAccessSubjectProvider>();
            services.AddSingleton<IAccessSubjectProvider>(new TestAccessSubjectProvider(callerId));

            services.RemoveAll<IAccountStatusReader>();
                services.AddSingleton<IAccountStatusReader>(
                   new FakeAccountStatusReader()
                        .With(StudentId, AccountState.Active)
                        .With(OtherStudentId, AccountState.Active));
        });
        }
    }

    [Test]
    public async Task Unauthenticated_request_returns_401()
    {
        var store = new InMemoryMembershipStore();

        using var factory = new ApiFactory(
            "Production", null, store);

        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync(
            $"/api/courses/{CourseId}/members",
            new { accountId = StudentId });

        Assert.That(response.StatusCode,
            Is.EqualTo(HttpStatusCode.Unauthorized));

        Assert.That(store.All, Is.Empty);
    }

    [Test]
    public async Task Student_request_returns_403()
    {
        var store = new InMemoryMembershipStore();
        store.Seed(CourseId, StudentId, MemberRole.Student);

        using var factory = new ApiFactory(
            "Development", StudentId, store);

        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync(
            $"/api/courses/{CourseId}/members",
            new { accountId = OtherStudentId });

        Assert.That(response.StatusCode,
            Is.EqualTo(HttpStatusCode.Forbidden));

        Assert.That(store.All, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task Spoofed_enrolledBy_does_not_grant_permission()
    {
        var store = new InMemoryMembershipStore();
        store.Seed(CourseId, StudentId, MemberRole.Student);

        using var factory = new ApiFactory(
            "Development", StudentId, store);

        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync(
            $"/api/courses/{CourseId}/members",
            new
            {
                accountId = OtherStudentId,
                enrolledBy = Guid.Parse(
                    "11111111-1111-1111-1111-111111111111")
            });

        Assert.That(response.StatusCode,
            Is.EqualTo(HttpStatusCode.Forbidden));

        Assert.That(store.All, Has.Count.EqualTo(1));
    }
    // AUD-04: telo odgovora nosi isti correlation ID kao zaglavlje X-Correlation-ID.
    [Test]
    public async Task Enrollment_uses_the_request_correlation_id()
    {
        var teacherId = Guid.NewGuid();
        var store = new InMemoryMembershipStore();
        store.Seed(CourseId, teacherId, MemberRole.Teacher);

        using var factory = new ApiFactory("Development", teacherId, store);
        using var response = await factory.EnrollWithSessionAsync(StudentId);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        var header = response.Headers.GetValues("X-Correlation-ID").Single();
        var body = await response.Content.ReadFromJsonAsync<CorrelationBody>();
        Assert.That(body!.CorrelationId, Is.EqualTo(header));
    }

    private sealed record CorrelationBody(string CorrelationId);

    [Test]
public async Task Teacher_of_own_course_can_enroll_student()
{
    var teacherId = Guid.NewGuid();
    var store = new InMemoryMembershipStore();

    store.Seed(CourseId, teacherId, MemberRole.Teacher);

    using var factory = new ApiFactory(
        "Development", teacherId, store);

    using var response = await factory.EnrollWithSessionAsync(StudentId);

    Assert.That(response.StatusCode,
        Is.EqualTo(HttpStatusCode.Created));

    Assert.That(store.All, Has.Count.EqualTo(2));

    var studentMembership = store.All.Single(
        m => m.AccountId == StudentId);

    Assert.Multiple(() =>
    {
        Assert.That(studentMembership.CourseId,
            Is.EqualTo(CourseId));

        Assert.That(studentMembership.Role,
            Is.EqualTo(MemberRole.Student));

        Assert.That(studentMembership.Status,
            Is.EqualTo(MemberStatus.Active));

        Assert.That(studentMembership.EnrolledBy,
            Is.EqualTo(teacherId));
    });
}


[Test]
public async Task Teacher_of_another_course_is_forbidden()
{
    var teacherId = Guid.NewGuid();
    var store = new InMemoryMembershipStore();

    store.Seed(Guid.NewGuid(), teacherId, MemberRole.Teacher);

    using var factory = new ApiFactory(
        "Development", teacherId, store);

    using var client = factory.CreateClient();

    var response = await client.PostAsJsonAsync(
        $"/api/courses/{CourseId}/members",
        new { accountId = StudentId });

    Assert.That(response.StatusCode,
        Is.EqualTo(HttpStatusCode.Forbidden));
}


[Test]
public async Task Administrator_can_enroll_student()
{
    var adminId = Guid.NewGuid();
    var store = new InMemoryMembershipStore();

    using var factory = new ApiFactory(
        "Development", adminId, store, adminId);

    using var response = await factory.EnrollWithSessionAsync(StudentId);

    Assert.That(response.StatusCode,
        Is.EqualTo(HttpStatusCode.Created));

    Assert.That(store.All, Has.Count.EqualTo(1));

    var membership = store.All.Single();

    Assert.Multiple(() =>
    {
        Assert.That(membership.CourseId,
            Is.EqualTo(CourseId));

        Assert.That(membership.AccountId,
            Is.EqualTo(StudentId));

        Assert.That(membership.Role,
            Is.EqualTo(MemberRole.Student));

        Assert.That(membership.EnrolledBy,
            Is.EqualTo(adminId));
    });
}


}
