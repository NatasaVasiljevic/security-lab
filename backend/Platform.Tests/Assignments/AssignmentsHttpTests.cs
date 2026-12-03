// ASN-05 TIM 13
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Platform.Access.Contracts;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Assignments.Contracts;
using Platform.Assignments.Domain.Enums;
using Platform.Assignments.Domain.Models;
using Platform.Assignments.Infrastructure;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Accounts;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Models.Accounts;
using Platform.Identity.Models.Sessions;
using Platform.Identity.Services.Sessions;

namespace Platform.Tests.Assignments;

// ASN-05: GET /api/assignments through the real HTTP pipeline (session check, central ACC-05 middleware,
// VisibleAssignmentsService). Only the outside sources are replaced: sessions (cookie value = user ID of a known
// test user), account status and course membership. Assignments and group membership are the in-memory
// Development stores, filled in OneTimeSetUp.
[TestFixture]
public sealed class AssignmentsHttpTests
{
    private const string StudentAId = "aaaaaaaa-0000-0000-0000-00000000000a";   // enrolled in CourseX, member of group-a
    private const string StudentBId = "bbbbbbbb-0000-0000-0000-00000000000b";   // enrolled in CourseX, member of group-b
    private const string OutsiderId = "cccccccc-0000-0000-0000-00000000000c";   // enrolled nowhere
    private const string TeacherId = "dddddddd-0000-0000-0000-00000000000d";    // teacher of CourseX
    private const string BlockedStudentId = "eeeeeeee-0000-0000-0000-00000000000e"; // blocked account, still has a session

    private static readonly Guid CourseX = Guid.Parse("10000000-0000-0000-0000-000000000001");
    private static readonly Guid CourseY = Guid.Parse("20000000-0000-0000-0000-000000000002");

    private static readonly Guid CourseAssignmentId = Guid.Parse("a0000000-0000-0000-0000-000000000001");
    private static readonly Guid GroupAAssignmentId = Guid.Parse("a0000000-0000-0000-0000-000000000002");
    private static readonly Guid GroupBAssignmentId = Guid.Parse("a0000000-0000-0000-0000-000000000003");
    private static readonly Guid CourseYAssignmentId = Guid.Parse("a0000000-0000-0000-0000-000000000004");

    private static readonly DateTimeOffset Due = new(2030, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private HostFactory _factory = null!;
    private HttpClient _client = null!;

    [OneTimeSetUp]
    public async Task SetUp()
    {
        _factory = new HostFactory();
        _client = _factory.CreateClient();

        var repository = _factory.Services.GetRequiredService<IAssignmentRepository>();
        await repository.AddAsync(Course(CourseAssignmentId, CourseX));
        await repository.AddAsync(Group(GroupAAssignmentId, CourseX, "group-a"));
        await repository.AddAsync(Group(GroupBAssignmentId, CourseX, "group-b"));
        await repository.AddAsync(Course(CourseYAssignmentId, CourseY));

        var groups = _factory.Services.GetRequiredService<InMemoryGroupMembership>();
        groups.Add(CourseX.ToString("D"), "group-a", StudentAId);
        groups.Add(CourseX.ToString("D"), "group-b", StudentBId);
    }

    [OneTimeTearDown]
    public void TearDown()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    [SetUp]
    public void ClearLog() => _factory.Log.Entries.Clear();

    [Test]
    public async Task List_WithoutSession_Returns401()
    {
        var response = await _client.SendAsync(Request(null, CourseX));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [Test]
    public async Task List_WithUnknownSession_Returns401()
    {
        var response = await _client.SendAsync(Request("ffffffff-0000-0000-0000-00000000000f", CourseX));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [Test]
    public async Task List_ForBlockedAccountWithSession_Returns401()
    {
        var response = await _client.SendAsync(Request(BlockedStudentId, CourseX));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [Test]
    public async Task List_GroupMember_SeesCourseAndOwnGroupAssignment_ButNotOtherGroups()
    {
        var response = await _client.SendAsync(Request(StudentAId, CourseX));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await IdsAsync(response), Is.EqualTo(new[] { CourseAssignmentId, GroupAAssignmentId }));
    }

    // The ASN-05 acceptance criterion: another group does not see a private assignment.
    [Test]
    public async Task List_StudentOfAnotherGroup_DoesNotSeeGroupAssignment_AndNothingAboutIt()
    {
        var response = await _client.SendAsync(Request(StudentBId, CourseX));
        var body = await response.Content.ReadAsStringAsync();

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(IdsFrom(body), Is.EqualTo(new[] { CourseAssignmentId, GroupBAssignmentId }));
        Assert.That(body, Does.Not.Contain(GroupAAssignmentId.ToString()));
        Assert.That(body, Does.Not.Contain("group-a"));
        Assert.That(body, Does.Not.Contain("NotGroupMember"));
    }

    [Test]
    public async Task List_HiddenAssignment_ReasonIsOnlyInServerLog()
    {
        var response = await _client.SendAsync(Request(StudentBId, CourseX));
        var body = await response.Content.ReadAsStringAsync();

        Assert.That(body, Does.Not.Contain("NotGroupMember"));
        Assert.That(
            _factory.Log.Entries,
            Has.Some.Matches<(string StudentId, Guid AssignmentId, string Reason)>(e =>
                e.StudentId == StudentBId && e.AssignmentId == GroupAAssignmentId && e.Reason == "NotGroupMember"));
    }

    [Test]
    public async Task List_NotEnrolledStudent_SeesNothing_EvenWhenAskingForTheCourse()
    {
        var response = await _client.SendAsync(Request(OutsiderId, CourseX));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await IdsAsync(response), Is.Empty);
    }

    [Test]
    public async Task List_ForeignCourseInRequest_OpensNothing()
    {
        // StudentA is enrolled in CourseX only; CourseY in the request must not open its assignment.
        var response = await _client.SendAsync(Request(StudentAId, CourseX, CourseY));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await IdsAsync(response), Is.EqualTo(new[] { CourseAssignmentId, GroupAAssignmentId }));
    }

    [Test]
    public async Task List_Teacher_IsNotAStudent_SeesNothing()
    {
        var response = await _client.SendAsync(Request(TeacherId, CourseX));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await IdsAsync(response), Is.Empty);
    }

    [Test]
    public async Task List_StudentIdInRequestIsIgnored_SessionDecides()
    {
        // A client-supplied studentId parameter is rejected, and a header cannot change the identity.
        var withParameter = Request(StudentBId, CourseX);
        withParameter.RequestUri = new Uri($"/api/assignments?courseId={CourseX:D}&studentId={StudentAId}", UriKind.Relative);
        var rejected = await _client.SendAsync(withParameter);

        var withHeader = Request(StudentBId, CourseX);
        withHeader.Headers.Add("X-Student-Id", StudentAId);
        var response = await _client.SendAsync(withHeader);

        Assert.That(rejected.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(await IdsAsync(response), Is.EqualTo(new[] { CourseAssignmentId, GroupBAssignmentId }));
    }

    [TestCase("")]
    [TestCase("?courseId=not-a-guid")]
    [TestCase("?courseId=00000000-0000-0000-0000-000000000000")]
    [TestCase("?courseId=10000000-0000-0000-0000-000000000001&other=1")]
    [TestCase("?courseId=")]
    public async Task List_WithInvalidQuery_Returns400(string query)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/assignments" + query);
        request.Headers.Add("Cookie", $"{SessionCookie.Name}={StudentAId}");

        var response = await _client.SendAsync(request);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(await response.Content.ReadAsStringAsync(), Does.Contain("invalid_input"));
    }

    [Test]
    public async Task List_WithTooManyCourses_Returns400()
    {
        var courses = Enumerable.Range(0, 21).Select(_ => Guid.NewGuid()).ToArray();

        var response = await _client.SendAsync(Request(StudentAId, courses));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
    }

    [Test]
    public async Task List_ResponseIsNotCached_AndDoesNotExposeGroupId()
    {
        var response = await _client.SendAsync(Request(StudentAId, CourseX));
        var body = await response.Content.ReadAsStringAsync();

        Assert.That(response.Headers.CacheControl?.NoStore, Is.True);
        Assert.That(body, Does.Not.Contain("group-a"));
        Assert.That(body.ToLowerInvariant(), Does.Not.Contain("groupid"));
    }

    // ASN-05 acceptance, direct call: a student of another group cannot open the private assignment by ID.
    [Test]
    public async Task GetById_GroupMember_OpensOwnGroupAssignment()
    {
        var response = await _client.SendAsync(ById(StudentAId, GroupAAssignmentId));
        var body = await response.Content.ReadAsStringAsync();

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(JsonDocument.Parse(body).RootElement.GetProperty("id").GetGuid(), Is.EqualTo(GroupAAssignmentId));
        Assert.That(body.ToLowerInvariant(), Does.Not.Contain("groupid"));
        Assert.That(response.Headers.CacheControl?.NoStore, Is.True);
    }

    [Test]
    public async Task GetById_StudentOfAnotherGroup_GetsSameAnswerAsForMissingAssignment()
    {
        var hidden = await _client.SendAsync(ById(StudentBId, GroupAAssignmentId));
        var missing = await _client.SendAsync(ById(StudentBId, Guid.NewGuid()));

        var hiddenBody = await hidden.Content.ReadAsStringAsync();
        Assert.That(hidden.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(missing.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(hiddenBody, Is.EqualTo(await missing.Content.ReadAsStringAsync()));
        Assert.That(hiddenBody, Does.Not.Contain("group-a").And.Not.Contain("NotGroupMember"));
    }

    [Test]
    public async Task GetById_HiddenAssignment_ReasonIsOnlyInServerLog()
    {
        await _client.SendAsync(ById(StudentBId, GroupAAssignmentId));

        Assert.That(
            _factory.Log.Entries,
            Has.Some.Matches<(string StudentId, Guid AssignmentId, string Reason)>(e =>
                e.StudentId == StudentBId && e.AssignmentId == GroupAAssignmentId && e.Reason == "NotGroupMember"));
    }

    [Test]
    public async Task GetById_CourseAssignment_OpensForEnrolledStudent()
    {
        var response = await _client.SendAsync(ById(StudentBId, CourseAssignmentId));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    [TestCase(OutsiderId)]
    [TestCase(TeacherId)]
    public async Task GetById_NotEnrolledStudentOrTeacher_Gets404(string user)
    {
        var response = await _client.SendAsync(ById(user, CourseAssignmentId));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
    }

    [Test]
    public async Task GetById_AssignmentOfForeignCourse_Gets404()
    {
        var response = await _client.SendAsync(ById(StudentAId, CourseYAssignmentId));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
    }

    [TestCase(null)]
    [TestCase("ffffffff-0000-0000-0000-00000000000f")]
    [TestCase(BlockedStudentId)]
    public async Task GetById_WithoutValidSession_Returns401(string? user)
    {
        var response = await _client.SendAsync(ById(user, GroupAAssignmentId));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [TestCase("not-a-guid")]
    [TestCase("00000000-0000-0000-0000-000000000000")]
    public async Task GetById_WithMalformedId_Gets404(string id)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, $"/api/assignments/{id}");
        request.Headers.Add("Cookie", $"{SessionCookie.Name}={StudentAId}");

        var response = await _client.SendAsync(request);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
    }

    private static HttpRequestMessage ById(string? user, Guid assignmentId)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, $"/api/assignments/{assignmentId:D}");
        if (user is not null)
        {
            request.Headers.Add("Cookie", $"{SessionCookie.Name}={user}");
        }

        return request;
    }

    private static HttpRequestMessage Request(string? user, params Guid[] courses)
    {
        var query = string.Join("&", courses.Select(c => $"courseId={c:D}"));
        var request = new HttpRequestMessage(HttpMethod.Get, $"/api/assignments?{query}");
        if (user is not null)
        {
            request.Headers.Add("Cookie", $"{SessionCookie.Name}={user}");
        }

        return request;
    }

    private static async Task<Guid[]> IdsAsync(HttpResponseMessage response) =>
        IdsFrom(await response.Content.ReadAsStringAsync());

    private static Guid[] IdsFrom(string json) =>
        JsonDocument.Parse(json).RootElement.EnumerateArray()
            .Select(e => e.GetProperty("id").GetGuid())
            .OrderBy(id => id)
            .ToArray();

    private static Assignment Course(Guid id, Guid course) =>
        new(id, course.ToString("D"), "revision-1", null, Due, 3, AssignmentScope.Course);

    private static Assignment Group(Guid id, Guid course, string group) =>
        new(id, course.ToString("D"), "revision-1", null, Due, 3, AssignmentScope.Group, groupId: group);

    private sealed class HostFactory : WebApplicationFactory<Program>
    {
        private static readonly HashSet<string> KnownUsers =
            [StudentAId, StudentBId, OutsiderId, TeacherId, BlockedStudentId];

        public RecordingLog Log { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<ISessionManager>();
                services.AddSingleton<ISessionManager, TestSessionManager>();

                services.RemoveAll<IAccountStatusReader>();
                services.AddSingleton<IAccountStatusReader, TestAccounts>();

                services.RemoveAll<IMembershipReader>();
                services.AddSingleton<IMembershipReader, TestMemberships>();

                // Always in memory, even if a local connection string exists.
                services.RemoveAll<IAssignmentRepository>();
                services.AddSingleton<IAssignmentRepository, InMemoryAssignmentRepository>();

                services.RemoveAll<IAssignmentVisibilityLog>();
                services.AddSingleton<IAssignmentVisibilityLog>(Log);
            });
        }

        private sealed class TestSessionManager : ISessionManager
        {
            // Same contract as SessionManager.ValidateAsync: a session of an unknown user or of an account that is
            // not Active (blocked, archived) is refused (SEC-03 / IDN-03).
            public Task<ValidateSession?> ValidateAsync(string token, CancellationToken ct = default) =>
                Task.FromResult(KnownUsers.Contains(token) && token != BlockedStudentId
                    ? new ValidateSession(Guid.NewGuid(), Guid.Parse(token), AuthLevel.Active)
                    : null);

            public Task<int> RevokeAllForUser(Guid userId, string reason, CancellationToken ct = default) =>
                throw new NotSupportedException();

            public Task<bool> RevokeSession(Guid ownerUserId, Guid sessionHandle, CancellationToken ct = default) =>
                throw new NotSupportedException();

            public Task<IReadOnlyList<SessionInfo>> ListForUser(Guid userId, CancellationToken ct = default) =>
                throw new NotSupportedException();
        }

        private sealed class TestAccounts : IAccountStatusReader
        {
            public Task<AccountSnapshot?> FindAsync(Guid accountId, CancellationToken cancellationToken = default)
            {
                var id = accountId.ToString("D");
                if (!KnownUsers.Contains(id))
                {
                    return Task.FromResult<AccountSnapshot?>(null);
                }

                var status = id == BlockedStudentId ? AccountStatus.Blocked : AccountStatus.Active;
                return Task.FromResult<AccountSnapshot?>(new AccountSnapshot(accountId, status));
            }
        }

        private sealed class TestMemberships : IMembershipReader
        {
            public ValueTask<CourseMembership?> GetAsync(
                Guid accountId,
                Guid courseId,
                CancellationToken cancellationToken = default)
            {
                var role = (accountId.ToString("D"), courseId) switch
                {
                    (StudentAId or StudentBId or BlockedStudentId, var c) when c == CourseX => CourseRole.Student,
                    (TeacherId, var c) when c == CourseX => CourseRole.Teacher,
                    _ => CourseRole.Unknown,
                };

                return ValueTask.FromResult<CourseMembership?>(role == CourseRole.Unknown
                    ? null
                    : new CourseMembership(
                        accountId, courseId, role, MembershipStatus.Active, new HashSet<string>(StringComparer.Ordinal)));
            }
        }
    }

    private sealed class RecordingLog : IAssignmentVisibilityLog
    {
        public List<(string StudentId, Guid AssignmentId, string Reason)> Entries { get; } = new();

        public ValueTask RecordHiddenAsync(
            string studentId,
            Guid assignmentId,
            string reasonCode,
            CancellationToken cancellationToken = default)
        {
            lock (Entries)
            {
                Entries.Add((studentId, assignmentId, reasonCode));
            }

            return ValueTask.CompletedTask;
        }
    }
}
