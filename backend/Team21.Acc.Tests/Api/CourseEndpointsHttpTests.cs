using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Platform.Access.Application.Options;
using Platform.Access.Composition;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Access.Middleware;
using Team21.Acc.Api.Access;
using Team21.Acc.Api.Courses;
using Team21.Acc.Core.Common;
using Team21.Acc.Core.Courses;
using Team21.Acc.Core.Interfaces;
using Team21.Acc.Infrastructure.Courses.Data;
using Team21.Acc.Infrastructure.Courses.Services;
using Team21.Acc.Tests.Support;

namespace Team21.Acc.Tests.Api;

/// <summary>
/// ACC-01 routes, ACC-05 middleware and course service with SQLite and isolated test permissions.
/// </summary>
public class CourseEndpointsHttpTests
{
    private static readonly Guid Administrator = Guid.NewGuid();
    private static readonly Guid Teacher = Guid.NewGuid();
    private static readonly Guid Student = Guid.NewGuid();

    private SqliteConnection _connection = null!;
    private WebApplication _app = null!;
    private HttpClient _client = null!;
    private RecordingAuditTrail _audit = null!;
    private FixtureCourseAuthorization _authorization = null!;

    [SetUp]
    public async Task SetUp()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        await _connection.OpenAsync();
        _audit = new RecordingAuditTrail();
        _authorization = new FixtureCourseAuthorization();

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = Environments.Development
        });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();

        var services = builder.Services;
        services.AddHttpContextAccessor();
        services.AddScoped<ICurrentActor, TestHeaderCurrentActor>();
        services.AddSingleton<IAuditTrail>(_audit);
        services.AddScoped<ICourseAudit>(_ => new TestCourseAudit(_audit));
        services.AddDbContext<CoursesDbContext>(options => options.UseSqlite(_connection));
        services.AddScoped<ICoursesDbContext>(provider => provider.GetRequiredService<CoursesDbContext>());

        // ACC-05 wants every policy registered before AddAccessControl(), same order as Program.cs
        services.AddTeam21AccessPolicies();
        services.AddScoped<ICourseAuthorization>(_ => _authorization);
        services.AddCourses();
        services.AddScoped<IAccessSubjectProvider, HeaderSubjectProvider>();

        // This host serves only the ACC-01 routes, so other modules' actions have no policy here.
        // They are still denied (NoPolicy); Platform.Api keeps the full coverage check at startup.
        services.AddSingleton(new AccessConfigurationOptions { RequirePolicyCoverage = false });
        services.AddDefaultContextualRules();
        services.AddAccessControl();
        services.AddAccessAspNet();

        _app = builder.Build();
        _app.UseRouting();
        _app.UseAccessControl();
        _app.MapCourses();

        await using (var scope = _app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CoursesDbContext>();
            await db.Database.EnsureCreatedAsync();
        }

        await _app.StartAsync();
        _client = _app.GetTestClient();
    }

    [TearDown]
    public async Task TearDown()
    {
        // SetUp may have failed before the host existed
        _client?.Dispose();
        if (_app is not null)
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }

        await _connection.DisposeAsync();
    }

    [Test]
    public async Task Create_Administrator_Returns201WithLocation()
    {
        var response = await SendAsync(HttpMethod.Post, "/api/courses", Administrator,
            new CreateCourseRequest("oib-101", "Information Security", "Intro"));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        var course = await response.Content.ReadFromJsonAsync<CourseDto>();

        Assert.Multiple(() =>
        {
            Assert.That(course!.Code, Is.EqualTo("OIB-101"));
            Assert.That(course.Status, Is.EqualTo("Active"));
            Assert.That(response.Headers.Location?.ToString(), Is.EqualTo($"/api/courses/{course.Id}"));
            Assert.That(_audit.Entries, Does.Contain(("course.create", course.Id, AuditOutcome.Success)));
        });
    }

    [Test]
    public async Task Create_Anonymous_Returns401()
    {
        var response = await SendAsync(HttpMethod.Post, "/api/courses", null,
            new CreateCourseRequest("ANON-101", "Anonymous", null));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(await CountCoursesAsync(), Is.Zero);
    }

    [Test]
    public async Task Create_Student_Returns403AndIsAudited()
    {
        var response = await SendAsync(HttpMethod.Post, "/api/courses", Student,
            new CreateCourseRequest("STU-101", "Student course", null));

        var count = await CountCoursesAsync();

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(count, Is.Zero);
            Assert.That(_audit.Entries, Does.Contain(("course.create", Guid.Empty, AuditOutcome.Denied)));
        });
    }

    [Test]
    public async Task Create_BlockedAccount_IsRefusedBeforeTheService()
    {
        var response = await SendAsync(HttpMethod.Post, "/api/courses", Administrator,
            new CreateCourseRequest("BLK-101", "Blocked", null), AccountState.Blocked);

        Assert.That(response.StatusCode, Is.AnyOf(HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden));
        Assert.That(await CountCoursesAsync(), Is.Zero);
    }

    [Test]
    public async Task Create_DuplicateCode_Returns409()
    {
        await CreateCourseAsync("DUP-101");

        var response = await SendAsync(HttpMethod.Post, "/api/courses", Administrator,
            new CreateCourseRequest("dup-101", "Again", null));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
    }

    [Test]
    public async Task Create_MissingName_Returns422()
    {
        var response = await SendAsync(HttpMethod.Post, "/api/courses", Administrator,
            new CreateCourseRequest("VAL-101", "  ", null));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.UnprocessableEntity));
    }

    [Test]
    public async Task Create_ScriptInName_IsStoredAsPlainText()
    {
        const string name = "<script>alert(1)</script>";

        var response = await SendAsync(HttpMethod.Post, "/api/courses", Administrator,
            new CreateCourseRequest("XSS-101", name, null));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        Assert.That(response.Content.Headers.ContentType?.MediaType, Is.EqualTo("application/json"));
        var course = await response.Content.ReadFromJsonAsync<CourseDto>();
        Assert.That(course!.Name, Is.EqualTo(name));
    }

    [Test]
    public async Task Archive_Teacher_Returns204AndCourseStaysReadable()
    {
        var course = await CreateCourseAsync("ARC-101");

        var archive = await SendAsync(HttpMethod.Post, $"/api/courses/{course.Id}/archive", Teacher);
        var again = await SendAsync(HttpMethod.Post, $"/api/courses/{course.Id}/archive", Teacher);
        var read = await SendAsync(HttpMethod.Get, $"/api/courses/{course.Id}", Student);

        var dto = await read.Content.ReadFromJsonAsync<CourseDto>();

        Assert.Multiple(() =>
        {
            Assert.That(archive.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
            Assert.That(again.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
            Assert.That(read.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(dto!.Status, Is.EqualTo("Archived"));
            Assert.That(dto.ArchivedAt, Is.Not.Null);
        });
    }

    [Test]
    public async Task Archive_ThenEnrollmentPolicy_RefusesNewEnrollment()
    {
        var course = await CreateCourseAsync("ENR-101");
        Assert.That(await CheckEnrollmentAsync(course.Id), Is.EqualTo(CourseEnrollmentDecision.Open));

        await SendAsync(HttpMethod.Post, $"/api/courses/{course.Id}/archive", Teacher);

        Assert.That(await CheckEnrollmentAsync(course.Id), Is.EqualTo(CourseEnrollmentDecision.Archived));
    }

    [Test]
    public async Task Archive_Student_Returns404SameAsMissingCourse()
    {
        var course = await CreateCourseAsync("IDOR-101");

        var forbidden = await SendAsync(HttpMethod.Post, $"/api/courses/{course.Id}/archive", Student);
        var missing = await SendAsync(HttpMethod.Post, $"/api/courses/{Guid.NewGuid()}/archive", Teacher);

        var forbiddenDetail = await ProblemDetailAsync(forbidden);
        var missingDetail = await ProblemDetailAsync(missing);

        Assert.Multiple(() =>
        {
            Assert.That(forbidden.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(missing.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(forbiddenDetail, Is.EqualTo(missingDetail));
            Assert.That(_audit.Entries, Does.Contain(("course.archive", Guid.Empty, AuditOutcome.Denied)));
        });

        var stillActive = await SendAsync(HttpMethod.Get, $"/api/courses/{course.Id}", Teacher);
        var dto = await stillActive.Content.ReadFromJsonAsync<CourseDto>();
        Assert.That(dto!.Status, Is.EqualTo("Active"));
    }

    [Test]
    public async Task Archive_Anonymous_Returns401()
    {
        var course = await CreateCourseAsync("ANA-101");

        var response = await SendAsync(HttpMethod.Post, $"/api/courses/{course.Id}/archive", null);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [Test]
    public async Task Archive_MalformedId_DoesNotReachTheService()
    {
        var response = await SendAsync(HttpMethod.Post, "/api/courses/not-a-guid/archive", Teacher);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(_audit.Entries, Is.Empty);
    }

    [Test]
    public async Task List_SignedIn_ReturnsCoursesSortedByCodeIncludingArchived()
    {
        await CreateCourseAsync("B-COURSE");
        var a = await CreateCourseAsync("A-COURSE");
        await SendAsync(HttpMethod.Post, $"/api/courses/{a.Id}/archive", Teacher);

        var response = await SendAsync(HttpMethod.Get, "/api/courses", Student);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var list = await response.Content.ReadFromJsonAsync<List<CourseDto>>();
        Assert.That(list!.Select(c => (c.Code, c.Status)),
            Is.EqualTo(new[] { ("A-COURSE", "Archived"), ("B-COURSE", "Active") }));
    }

    [Test]
    public async Task List_Anonymous_Returns401WithoutData()
    {
        await CreateCourseAsync("HID-101");

        var response = await SendAsync(HttpMethod.Get, "/api/courses", null);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(await response.Content.ReadAsStringAsync(), Does.Not.Contain("HID-101"));
    }

    [Test]
    public async Task Get_MissingCourse_Returns404()
    {
        var response = await SendAsync(HttpMethod.Get, $"/api/courses/{Guid.NewGuid()}", Student);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
    }

    [Test]
    public async Task UndeclaredMethod_IsDeniedByDefault()
    {
        var course = await CreateCourseAsync("DEL-101");

        var response = await SendAsync(HttpMethod.Delete, $"/api/courses/{course.Id}", Teacher);

        // No DELETE route exists; the ACC-05 middleware fails closed instead of answering 405
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(await CountCoursesAsync(), Is.EqualTo(1));
    }

    [Test]
    public async Task AuthorizationUnavailable_Returns503WithoutMutationOrDenialAudit()
    {
        var course = await CreateCourseAsync("AUTH-503");
        var auditBefore = _audit.Entries.ToArray();
        _authorization.Failure = Error.Unavailable("Course authorization is temporarily unavailable.");

        using var create = await SendAsync(HttpMethod.Post, "/api/courses", Administrator,
            new CreateCourseRequest("NEW-503", "New course", null));
        using var archive = await SendAsync(HttpMethod.Post, $"/api/courses/{course.Id}/archive", Teacher);
        using var read = await SendAsync(HttpMethod.Get, $"/api/courses/{course.Id}", Teacher);

        foreach (var response in new[] { create, archive, read })
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
            Assert.That(await ProblemDetailAsync(response), Is.EqualTo(_authorization.Failure.Message));
        }

        Assert.That(_audit.Entries, Is.EqualTo(auditBefore));
        Assert.That(await CountCoursesAsync(), Is.EqualTo(1));
        Assert.That(await CheckEnrollmentAsync(course.Id), Is.EqualTo(CourseEnrollmentDecision.Open));
    }

    [Test]
    public async Task List_AuthorizationUnavailableAfterVisibleCourse_Returns503WithoutPartialData()
    {
        var visible = await CreateCourseAsync("A-AUTH-503");
        var failing = await CreateCourseAsync("Z-AUTH-503");
        _authorization.UnavailableViewCourse = failing.Id;

        using var response = await SendAsync(HttpMethod.Get, "/api/courses", Student);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
        var content = await response.Content.ReadAsStringAsync();
        Assert.That(content, Does.Not.Contain(visible.Id.ToString()).And.Not.Contain(visible.Code));
        Assert.That(_authorization.ViewChecks, Is.EqualTo(new[] { visible.Id, failing.Id }));
    }

    private async Task<CourseDto> CreateCourseAsync(string code)
    {
        var response = await SendAsync(HttpMethod.Post, "/api/courses", Administrator,
            new CreateCourseRequest(code, $"Course {code}", null));
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Created), code);
        var course = (await response.Content.ReadFromJsonAsync<CourseDto>())!;
        _authorization.CoursesWithMembers.Add(course.Id);
        return course;
    }

    private async Task<HttpResponseMessage> SendAsync(
        HttpMethod method,
        string url,
        Guid? user,
        object? body = null,
        AccountState state = AccountState.Active)
    {
        using var request = new HttpRequestMessage(method, url);
        if (user is Guid id)
        {
            request.Headers.Add(TestHeaderCurrentActor.HeaderName, id.ToString());
            request.Headers.Add(HeaderSubjectProvider.StateHeader, state.ToString());
        }

        if (body is not null)
            request.Content = JsonContent.Create(body);

        return await _client.SendAsync(request);
    }

    private async Task<int> CountCoursesAsync()
    {
        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ICoursesDbContext>();
        return await db.Courses.IgnoreQueryFilters().CountAsync();
    }

    private async Task<CourseEnrollmentDecision> CheckEnrollmentAsync(Guid courseId)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        var policy = scope.ServiceProvider.GetRequiredService<ICourseEnrollmentPolicy>();
        return await policy.CheckAsync(courseId);
    }

    private static async Task<string?> ProblemDetailAsync(HttpResponseMessage response)
    {
        var problem = await response.Content.ReadFromJsonAsync<Microsoft.AspNetCore.Mvc.ProblemDetails>();
        return problem?.Detail;
    }

    private sealed class FixtureCourseAuthorization : ICourseAuthorization
    {
        public HashSet<Guid> CoursesWithMembers { get; } = [];
        public Error? Failure { get; set; }
        public Guid? UnavailableViewCourse { get; set; }
        public List<Guid> ViewChecks { get; } = [];

        public Task<Result<bool>> CanCreateAsync(Guid userId, CancellationToken cancellationToken = default) =>
            Task.FromResult<Result<bool>>(Failure is { } error ? error : userId == Administrator);

        public Task<Result<bool>> CanArchiveAsync(Guid userId, Guid courseId, CancellationToken cancellationToken = default) =>
            Task.FromResult<Result<bool>>(Failure is { } error ? error : userId == Teacher && CoursesWithMembers.Contains(courseId));

        public Task<Result<bool>> CanViewAsync(Guid userId, Guid courseId, CancellationToken cancellationToken = default)
        {
            ViewChecks.Add(courseId);
            if (Failure is { } error)
                return Task.FromResult<Result<bool>>(error);
            if (UnavailableViewCourse == courseId)
                return Task.FromResult<Result<bool>>(Error.Unavailable("Course authorization is temporarily unavailable."));
            return Task.FromResult<Result<bool>>((userId == Teacher || userId == Student) && CoursesWithMembers.Contains(courseId));
        }
    }

    /// <summary>Stands in for the IDN session: the X-Test-User header with an account state.</summary>
    private sealed class HeaderSubjectProvider(ICurrentActor actor) : IAccessSubjectProvider
    {
        public const string StateHeader = "X-Test-State";

        public ValueTask<SubjectRef?> GetSubjectAsync(HttpContext httpContext, CancellationToken cancellationToken = default)
        {
            if (actor.UserId is not { } id)
                return ValueTask.FromResult<SubjectRef?>(null);

            var state = Enum.TryParse<AccountState>(httpContext.Request.Headers[StateHeader], out var parsed)
                ? parsed
                : AccountState.Active;

            return ValueTask.FromResult<SubjectRef?>(new SubjectRef(id.ToString(), state));
        }
    }

    private sealed class RecordingAuditTrail : IAuditTrail
    {
        private readonly List<(string, Guid, AuditOutcome)> _entries = [];

        public IReadOnlyList<(string Action, Guid ResourceId, AuditOutcome Outcome)> Entries
        {
            get { lock (_entries) return _entries.ToList(); }
        }

        public Task RecordAsync(string action, Guid resourceId, AuditOutcome outcome, CancellationToken ct = default)
        {
            lock (_entries) _entries.Add((action, resourceId, outcome));
            return Task.CompletedTask;
        }
    }
}
