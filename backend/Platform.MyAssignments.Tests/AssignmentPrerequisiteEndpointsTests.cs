using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Platform.Access.Contracts;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.AssignmentOverview.Infrastructure;
using Platform.AssignmentPrerequisites.Contracts;
using Platform.Assignments.Contracts;
using Platform.Assignments.Domain.Enums;
using Platform.Assignments.Domain.Models;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Accounts;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Models.Accounts;
using Platform.Identity.Models.Sessions;
using Platform.Identity.Services.Sessions;

namespace Platform.MyAssignments.Tests;

// ASN-07: nastavnik kursa postavlja preduslove kroz pravi HTTP pipeline (sesija, CSRF, centralni Access,
// endpoint, katalog i isto skladište koje čitaju lista i start). Zamenjeni su samo sesija, status naloga i CSRF.
[TestFixture]
public sealed class AssignmentPrerequisiteEndpointsTests
{
    private const string Teacher = DevelopmentAssignmentData.TeacherId;
    private const string Student = DevelopmentAssignmentData.StudentId;
    private const string CsrfValue = "test-csrf-token";

    private static readonly DateTimeOffset Due = new(2027, 1, 31, 22, 59, 0, TimeSpan.Zero);

    private HostFactory _factory = null!;
    private HttpClient _client = null!;
    private IAssignmentRepository _assignments = null!;
    private IAssignmentPrerequisiteStore _store = null!;

    [OneTimeSetUp]
    public void SetUp()
    {
        _factory = new HostFactory("Development");
        _client = _factory.CreateClient();
        _assignments = _factory.Services.GetRequiredService<IAssignmentRepository>();
        _store = _factory.Services.GetRequiredService<IAssignmentPrerequisiteStore>();
    }

    [OneTimeTearDown]
    public void TearDown()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    // Pozitivan tok: nastavnik doda vezu, vidi je u listi kursa, a student odmah vidi dodelu kao zaključanu.
    [Test]
    public async Task Teacher_AddsPrerequisite_AndStudentSeesAssignmentLocked()
    {
        var assignment = await NewAssignmentAsync(DevelopmentAssignmentData.CourseOib);

        var add = await _client.SendAsync(Add(Teacher, DevelopmentAssignmentData.CourseOib,
            assignment, DevelopmentAssignmentData.OibAssignmentId));

        Assert.That(add.StatusCode, Is.EqualTo(HttpStatusCode.Created));

        var list = await _client.SendAsync(Get(Teacher, DevelopmentAssignmentData.CourseOib));
        Assert.That(list.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        using (var json = JsonDocument.Parse(await list.Content.ReadAsStringAsync()))
        {
            var link = json.RootElement.GetProperty("prerequisites").EnumerateArray()
                .Single(p => p.GetProperty("assignmentId").GetGuid() == assignment);
            Assert.That(link.GetProperty("requiredAssignmentId").GetGuid(), Is.EqualTo(DevelopmentAssignmentData.OibAssignmentId));
            Assert.That(link.GetProperty("completionRequirement").GetString(), Is.EqualTo("passed"));
        }

        var item = await StudentListItemAsync(assignment);
        Assert.That(item.GetProperty("isLocked").GetBoolean(), Is.True);
        Assert.That(item.GetProperty("availability").GetString(), Is.EqualTo("locked"));
    }

    // Autor veze je nastavnik iz sesije, ne iz tela zahteva.
    [Test]
    public async Task Teacher_AuthorIsTakenFromSession()
    {
        var assignment = await NewAssignmentAsync(DevelopmentAssignmentData.CourseOib);
        var request = Add(Teacher, DevelopmentAssignmentData.CourseOib, assignment, DevelopmentAssignmentData.OibAssignmentId,
            extra: new Dictionary<string, object?> { ["createdById"] = Student });

        var response = await _client.SendAsync(request);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        var stored = await _store.GetForAssignmentAsync(assignment);
        Assert.That(stored.Single().CreatedById, Is.EqualTo(Teacher));
    }

    [Test]
    public async Task Teacher_RemovesPrerequisite_AndAssignmentIsUnlocked()
    {
        var assignment = await NewAssignmentAsync(DevelopmentAssignmentData.CourseOib);
        await _client.SendAsync(Add(Teacher, DevelopmentAssignmentData.CourseOib, assignment, DevelopmentAssignmentData.OibAssignmentId));

        var remove = await _client.SendAsync(Remove(Teacher, DevelopmentAssignmentData.CourseOib,
            assignment, DevelopmentAssignmentData.OibAssignmentId));

        Assert.That(remove.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
        Assert.That(await _store.GetForAssignmentAsync(assignment), Is.Empty);
        var item = await StudentListItemAsync(assignment);
        Assert.That(item.GetProperty("isLocked").GetBoolean(), Is.False);
    }

    // Student ne sme da menja preduslove ni svog kursa; ništa se ne upisuje.
    [Test]
    public async Task Student_IsDenied_AndNothingIsStored()
    {
        var assignment = await NewAssignmentAsync(DevelopmentAssignmentData.CourseOib);

        var add = await _client.SendAsync(Add(Student, DevelopmentAssignmentData.CourseOib,
            assignment, DevelopmentAssignmentData.OibAssignmentId));
        var list = await _client.SendAsync(Get(Student, DevelopmentAssignmentData.CourseOib));

        Assert.That(add.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(list.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(await _store.GetForAssignmentAsync(assignment), Is.Empty);
    }

    // Nastavnik koji ne predaje kurs dobija isto odbijanje kao student.
    [Test]
    public async Task TeacherOfAnotherCourse_IsDenied_AndNothingIsStored()
    {
        var assignment = await NewAssignmentAsync(DevelopmentAssignmentData.CourseOther);

        var add = await _client.SendAsync(Add(Teacher, DevelopmentAssignmentData.CourseOther,
            assignment, DevelopmentAssignmentData.OtherCourseAssignmentId));
        var remove = await _client.SendAsync(Remove(Teacher, DevelopmentAssignmentData.CourseOther,
            assignment, DevelopmentAssignmentData.OtherCourseAssignmentId));

        Assert.That(add.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(remove.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(await _store.GetForAssignmentAsync(assignment), Is.Empty);
    }

    [Test]
    public async Task WithoutSession_Returns401_AndNothingIsStored()
    {
        var assignment = await NewAssignmentAsync(DevelopmentAssignmentData.CourseOib);

        var add = await _client.SendAsync(Add(null, DevelopmentAssignmentData.CourseOib,
            assignment, DevelopmentAssignmentData.OibAssignmentId));

        Assert.That(add.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(await _store.GetForAssignmentAsync(assignment), Is.Empty);
    }

    // Preduslov mora biti sa istog kursa; i dodela sa kursa koji nastavnik predaje, ali iz drugog kursa, se odbija.
    [Test]
    public async Task PrerequisiteFromAnotherCourse_IsRejected()
    {
        var assignment = await NewAssignmentAsync(DevelopmentAssignmentData.CourseOib);

        var response = await _client.SendAsync(Add(Teacher, DevelopmentAssignmentData.CourseOib,
            assignment, DevelopmentAssignmentData.SecurityAssignmentId));

        await AssertErrorAsync(response, HttpStatusCode.BadRequest, "assignment_not_in_course");
        Assert.That(await _store.GetForAssignmentAsync(assignment), Is.Empty);
    }

    [Test]
    public async Task AssignmentCannotDependOnItself()
    {
        var assignment = await NewAssignmentAsync(DevelopmentAssignmentData.CourseOib);

        var response = await _client.SendAsync(Add(Teacher, DevelopmentAssignmentData.CourseOib, assignment, assignment));

        await AssertErrorAsync(response, HttpStatusCode.BadRequest, "invalid_input");
        Assert.That(await _store.GetForAssignmentAsync(assignment), Is.Empty);
    }

    // Razvojni podaci već imaju vezu "zaključana zahteva OIB vežbu 1"; obrnuta veza bi napravila ciklus.
    [Test]
    public async Task Cycle_IsRejected()
    {
        var response = await _client.SendAsync(Add(Teacher, DevelopmentAssignmentData.CourseOib,
            DevelopmentAssignmentData.OibAssignmentId, DevelopmentLockData.LockedAssignmentId));

        await AssertErrorAsync(response, HttpStatusCode.Conflict, "prerequisite_cycle");
        Assert.That(await _store.GetForAssignmentAsync(DevelopmentAssignmentData.OibAssignmentId), Is.Empty);
    }

    [Test]
    public async Task Duplicate_IsRejected()
    {
        var assignment = await NewAssignmentAsync(DevelopmentAssignmentData.CourseOib);
        await _client.SendAsync(Add(Teacher, DevelopmentAssignmentData.CourseOib, assignment, DevelopmentAssignmentData.OibAssignmentId));

        var response = await _client.SendAsync(Add(Teacher, DevelopmentAssignmentData.CourseOib,
            assignment, DevelopmentAssignmentData.OibAssignmentId));

        await AssertErrorAsync(response, HttpStatusCode.Conflict, "prerequisite_duplicate");
        Assert.That(await _store.GetForAssignmentAsync(assignment), Has.Count.EqualTo(1));
    }

    [TestCase("{}")]
    [TestCase("{\"assignmentId\":\"a0000000-0000-0000-0000-000000000001\"}")]
    [TestCase("{\"assignmentId\":\"a0000000-0000-0000-0000-000000000004\",\"requiredAssignmentId\":\"a0000000-0000-0000-0000-000000000001\",\"completionRequirement\":\"any\"}")]
    public async Task InvalidBody_IsRejected(string body)
    {
        var request = Request(HttpMethod.Post, Teacher, PrerequisitesPath(DevelopmentAssignmentData.CourseOib));
        request.Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");

        var response = await _client.SendAsync(request);

        await AssertErrorAsync(response, HttpStatusCode.BadRequest, "invalid_input");
    }

    // Veza drugog kursa se ne može obrisati kroz rutu kursa koji nastavnik predaje.
    [Test]
    public async Task Remove_LinkOfAnotherCourse_ReturnsNotFound_AndLinkStays()
    {
        var response = await _client.SendAsync(Remove(Teacher, DevelopmentAssignmentData.CourseSecurity,
            DevelopmentLockData.LockedAssignmentId, DevelopmentAssignmentData.OibAssignmentId));

        await AssertErrorAsync(response, HttpStatusCode.NotFound, "not_found");
        Assert.That(await _store.GetForAssignmentAsync(DevelopmentLockData.LockedAssignmentId), Is.Not.Empty);
    }

    [Test]
    public async Task Add_WithoutCsrfToken_IsRejected_AndNothingIsStored()
    {
        var assignment = await NewAssignmentAsync(DevelopmentAssignmentData.CourseOib);
        var request = Add(Teacher, DevelopmentAssignmentData.CourseOib, assignment, DevelopmentAssignmentData.OibAssignmentId);
        request.Headers.Remove("X-CSRF-TOKEN");

        var response = await _client.SendAsync(request);

        Assert.That((int)response.StatusCode, Is.InRange(400, 403));
        Assert.That(await _store.GetForAssignmentAsync(assignment), Is.Empty);
    }

    // Van Developmenta skladište nije povezano: kontrolisan 503 bez podataka, i za pravog nastavnika.
    [Test]
    public async Task OutsideDevelopment_Teacher_Gets503WithoutData()
    {
        using var factory = new HostFactory("Production", teacherOfEveryCourse: true);
        using var client = factory.CreateClient();

        var list = await client.SendAsync(Get(Teacher, DevelopmentAssignmentData.CourseOib));

        await AssertErrorAsync(list, HttpStatusCode.ServiceUnavailable, "service_unavailable");
        var body = await list.Content.ReadAsStringAsync();
        Assert.That(body, Does.Not.Contain("prerequisites"));
        Assert.That(body, Does.Not.Contain("Unavailable"));
    }

    private async Task<Guid> NewAssignmentAsync(string courseId)
    {
        var assignment = new Assignment(Guid.NewGuid(), courseId, "rev-" + Guid.NewGuid().ToString("N")[..8],
            null, Due, 3, AssignmentScope.Course);
        await _assignments.AddAsync(assignment);
        return assignment.Id;
    }

    private async Task<JsonElement> StudentListItemAsync(Guid assignmentId)
    {
        var response = await _client.SendAsync(Request(HttpMethod.Get, Student, "/api/me/assignments"));
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("assignments").EnumerateArray()
            .Single(a => a.GetProperty("assignmentId").GetGuid() == assignmentId)
            .Clone();
    }

    private static async Task AssertErrorAsync(HttpResponseMessage response, HttpStatusCode status, string error)
    {
        Assert.That(response.StatusCode, Is.EqualTo(status));
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.That(json.RootElement.GetProperty("error").GetString(), Is.EqualTo(error));
        Assert.That(json.RootElement.GetProperty("correlationId").GetString(), Is.Not.Empty);
    }

    private static string PrerequisitesPath(string courseId) => $"/api/courses/{courseId}/assignment-prerequisites";

    private static HttpRequestMessage Get(string? user, string courseId) =>
        Request(HttpMethod.Get, user, PrerequisitesPath(courseId));

    private static HttpRequestMessage Add(
        string? user,
        string courseId,
        Guid assignmentId,
        Guid requiredAssignmentId,
        Dictionary<string, object?>? extra = null)
    {
        var body = new Dictionary<string, object?>
        {
            ["assignmentId"] = assignmentId,
            ["requiredAssignmentId"] = requiredAssignmentId
        };
        foreach (var (key, value) in extra ?? [])
        {
            body[key] = value;
        }

        var request = Request(HttpMethod.Post, user, PrerequisitesPath(courseId));
        request.Content = JsonContent.Create(body);
        return request;
    }

    private static HttpRequestMessage Remove(string? user, string courseId, Guid assignmentId, Guid requiredAssignmentId) =>
        Request(HttpMethod.Delete, user, $"{PrerequisitesPath(courseId)}/{assignmentId:D}/{requiredAssignmentId:D}");

    private static HttpRequestMessage Request(HttpMethod method, string? user, string path)
    {
        var request = new HttpRequestMessage(method, path);
        if (user is not null)
        {
            request.Headers.Add("Cookie", $"{SessionCookie.Name}={user}");
        }

        request.Headers.Add("X-CSRF-TOKEN", CsrfValue);
        return request;
    }

    private sealed class HostFactory(string environment, bool teacherOfEveryCourse = false) : WebApplicationFactory<Program>
    {
        private static readonly HashSet<string> KnownUsers = [Teacher, Student];

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment(environment);
            builder.ConfigureLogging(logging => logging.ClearProviders());
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<ISessionManager>();
                services.AddSingleton<ISessionManager, TestSessionManager>();

                services.RemoveAll<IAccountStatusReader>();
                services.AddSingleton<IAccountStatusReader, TestAccounts>();

                services.RemoveAll<IAntiforgery>();
                services.AddSingleton<IAntiforgery, HeaderAntiforgery>();

                if (teacherOfEveryCourse)
                {
                    services.RemoveAll<IMembershipReader>();
                    services.AddSingleton<IMembershipReader, TeacherEverywhere>();
                }
            });
        }

        private sealed class TestSessionManager : ISessionManager
        {
            public Task<ValidateSession?> ValidateAsync(string token, CancellationToken ct = default) =>
                Task.FromResult(KnownUsers.Contains(token)
                    ? new ValidateSession(Guid.NewGuid(), Guid.Parse(token), AuthLevel.Active)
                    : null);

            public Task<int> RevokeAllForUser(Guid userId, string reason, CancellationToken ct = default) =>
                Task.FromResult(0);

            public Task<bool> RevokeSession(Guid ownerUserId, Guid sessionHandle, CancellationToken ct = default) =>
                Task.FromResult(false);

            public Task<IReadOnlyList<SessionInfo>> ListForUser(Guid userId, CancellationToken ct = default) =>
                Task.FromResult<IReadOnlyList<SessionInfo>>(Array.Empty<SessionInfo>());
        }

        private sealed class TestAccounts : IAccountStatusReader
        {
            public Task<AccountSnapshot?> FindAsync(Guid accountId, CancellationToken cancellationToken = default) =>
                Task.FromResult<AccountSnapshot?>(KnownUsers.Contains(accountId.ToString("D"))
                    ? new AccountSnapshot(accountId, AccountStatus.Active)
                    : null);
        }

        private sealed class TeacherEverywhere : IMembershipReader
        {
            public ValueTask<CourseMembership?> GetAsync(Guid accountId, Guid courseId, CancellationToken cancellationToken = default) =>
                ValueTask.FromResult<CourseMembership?>(new CourseMembership(
                    accountId, courseId, CourseRole.Teacher, MembershipStatus.Active, new HashSet<string>()));
        }
    }

    private sealed class HeaderAntiforgery : IAntiforgery
    {
        public AntiforgeryTokenSet GetAndStoreTokens(HttpContext httpContext) => GetTokens(httpContext);

        public AntiforgeryTokenSet GetTokens(HttpContext httpContext) =>
            new(CsrfValue, "cookie-token", "RequestVerificationToken", "X-CSRF-TOKEN");

        public Task<bool> IsRequestValidAsync(HttpContext httpContext) =>
            Task.FromResult(httpContext.Request.Headers["X-CSRF-TOKEN"] == CsrfValue);

        public void SetCookieTokenAndHeader(HttpContext httpContext)
        {
        }

        public Task ValidateRequestAsync(HttpContext httpContext) =>
            httpContext.Request.Headers["X-CSRF-TOKEN"] == CsrfValue
                ? Task.CompletedTask
                : Task.FromException(new AntiforgeryValidationException("CSRF token missing."));
    }
}
