// ASN-04 / ASN-06 TIM 15 (member 5: audit and API)
using System.Net;
using System.Text;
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
using Platform.Assignments.Contracts;
using Platform.Assignments.Domain.Enums;
using Platform.Assignments.Domain.Models;
using Platform.Assignments.Infrastructure;
using Platform.Audit.Contracts;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Accounts;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Models.Accounts;
using Platform.Identity.Models.Sessions;
using Platform.Identity.Services.Sessions;

namespace Platform.Tests.Assignments;

// ASN-04 and ASN-06 through the real HTTP pipeline: CSRF middleware, central ACC-05 Access middleware, the
// controllers, StartAttemptService and ExtendDeadlineService (unchanged), and AssignmentAuditWriter.
// Replaced are only the outside sources (session, account status, membership, central audit store) and the ports
// that members 1 and 4 implement (attempt store, deadline store, the two authorization ports). The fakes keep the
// port contracts: the attempt store enforces MaxAttempts and the idempotency key, the deadline store rejects a
// stale save, the authorization fakes allow only an active student or the teacher of the course.
[TestFixture]
public sealed class AssignmentCommandsHttpTests
{
    private const string StudentAId = "aaaaaaaa-0000-0000-0000-00000000000a";     // student of CourseX
    private const string StudentBId = "bbbbbbbb-0000-0000-0000-00000000000b";     // student of CourseX
    private const string OutsiderId = "cccccccc-0000-0000-0000-00000000000c";     // member of nothing
    private const string TeacherId = "dddddddd-0000-0000-0000-00000000000d";      // teacher of CourseX
    private const string ForeignTeacherId = "ffffffff-0000-0000-0000-0000000000f1"; // teacher of CourseY
    private const string BlockedId = "eeeeeeee-0000-0000-0000-00000000000e";      // blocked account

    private const string CsrfValue = "test-csrf-token";

    private static readonly Guid CourseX = Guid.Parse("10000000-0000-0000-0000-000000000001");
    private static readonly Guid CourseY = Guid.Parse("20000000-0000-0000-0000-000000000002");
    private static readonly DateTimeOffset Due = new(2030, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private HostFactory _factory = null!;
    private HttpClient _client = null!;
    private IAssignmentRepository _repository = null!;

    [OneTimeSetUp]
    public void SetUp()
    {
        _factory = new HostFactory();
        _client = _factory.CreateClient();
        _repository = _factory.Services.GetRequiredService<IAssignmentRepository>();
    }

    [OneTimeTearDown]
    public void TearDown()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    [SetUp]
    public void ClearAudit() => _factory.Central.Clear();

    // ---------------------------------------------------------------- ASN-04: start attempt

    [Test]
    public async Task Start_EnrolledStudent_Returns201WithAttempt()
    {
        var assignment = await AddAsync(CourseX, maxAttempts: 2);

        var response = await _client.SendAsync(Start(StudentAId, assignment, Guid.NewGuid()));
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        Assert.That(body.GetProperty("assignmentId").GetGuid(), Is.EqualTo(assignment));
        Assert.That(body.GetProperty("attemptId").GetGuid(), Is.Not.EqualTo(Guid.Empty));
        Assert.That(response.Headers.CacheControl?.NoStore, Is.True);
        Assert.That(_factory.Attempts.CountFor(assignment, StudentAId), Is.EqualTo(1));
    }

    // ASN-04 acceptance: an attempt above the limit is refused without creating anything or changing results.
    [Test]
    public async Task Start_AboveMaxAttempts_Returns409_AndCreatesNothing()
    {
        var assignment = await AddAsync(CourseX, maxAttempts: 1);

        var first = await _client.SendAsync(Start(StudentBId, assignment, Guid.NewGuid()));
        var second = await _client.SendAsync(Start(StudentBId, assignment, Guid.NewGuid()));

        Assert.That(first.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        Assert.That(second.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        Assert.That(await second.Content.ReadAsStringAsync(), Does.Contain("attempt_limit_reached"));
        Assert.That(_factory.Attempts.CountFor(assignment, StudentBId), Is.EqualTo(1));
    }

    [Test]
    public async Task Start_AboveMaxAttempts_IsAuditedCentrallyAsDenied()
    {
        var assignment = await AddAsync(CourseX, maxAttempts: 1);
        await _client.SendAsync(Start(StudentAId, assignment, Guid.NewGuid()));

        await _client.SendAsync(Start(StudentAId, assignment, Guid.NewGuid()));

        // One record per refusal: access.denied only, no assignment.attempt.started Denied.
        var denied = _factory.Central.Drafts.Where(d => d.Outcome == AuditOutcome.Denied).ToList();
        Assert.That(denied, Has.Count.EqualTo(1));
        Assert.That(denied[0].EventType, Is.EqualTo(AuditEventTypes.AccessDenied));
        Assert.That(denied[0].CourseId, Is.EqualTo(CourseX));
        Assert.That(denied[0].Details!["policyId"], Is.EqualTo("asn04.attempt_limit"));
    }

    [Test]
    public async Task Start_Success_IsAuditedAsAttemptStarted_WithTheNewAttempt()
    {
        var assignment = await AddAsync(CourseX, maxAttempts: 2);

        var response = await _client.SendAsync(Start(StudentAId, assignment, Guid.NewGuid()));
        var attemptId = await AttemptIdAsync(response);

        var draft = _factory.Central.Drafts.Single();
        Assert.That(draft.EventType, Is.EqualTo(AuditEventTypes.AssignmentAttemptStarted));
        Assert.That(draft.Outcome, Is.EqualTo(AuditOutcome.Success));
        Assert.That(draft.CourseId, Is.EqualTo(CourseX));
        Assert.That(draft.Resource, Is.EqualTo(new AuditResourceRef(AuditResourceTypes.Attempt, attemptId.ToString("D"))));
        Assert.That(draft.Details!["assignmentId"], Is.EqualTo(assignment.ToString("D")));
    }

    [Test]
    public async Task Start_ExpiredAssignment_IsAuditedAsAttemptStartedFailure()
    {
        var assignment = await AddAsync(CourseX, maxAttempts: 3, due: new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero));

        await _client.SendAsync(Start(StudentAId, assignment, Guid.NewGuid()));

        var draft = _factory.Central.Drafts.Single();
        Assert.That(draft.EventType, Is.EqualTo(AuditEventTypes.AssignmentAttemptStarted));
        Assert.That(draft.Outcome, Is.EqualTo(AuditOutcome.Failure));
        Assert.That(draft.Details!["reasonCode"], Is.EqualTo("not_available"));
    }

    // ATT-01 with ASN-04: a repeated request (double click) returns the same attempt and uses one slot only.
    [Test]
    public async Task Start_SameIdempotencyKey_ReturnsSameAttempt_AndCountsOnce()
    {
        var assignment = await AddAsync(CourseX, maxAttempts: 2);
        var key = Guid.NewGuid();

        var first = await _client.SendAsync(Start(StudentAId, assignment, key));
        var second = await _client.SendAsync(Start(StudentAId, assignment, key));

        Assert.That(await AttemptIdAsync(second), Is.EqualTo(await AttemptIdAsync(first)));
        Assert.That(_factory.Attempts.CountFor(assignment, StudentAId), Is.EqualTo(1));
    }

    [Test]
    public async Task Start_StudentIdInBodyOrHeader_IsIgnored_SessionDecides()
    {
        var assignment = await AddAsync(CourseX, maxAttempts: 3);
        var request = Start(StudentBId, assignment, Guid.NewGuid());
        request.Content = Json($$"""{"studentId":"{{StudentAId}}"}""");
        request.Headers.Add("X-Student-Id", StudentAId);

        var response = await _client.SendAsync(request);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        Assert.That(_factory.Attempts.CountFor(assignment, StudentBId), Is.EqualTo(1));
        Assert.That(_factory.Attempts.CountFor(assignment, StudentAId), Is.EqualTo(0));
    }

    [Test]
    public async Task Start_UnknownAndForeignAssignment_GetSame403()
    {
        var foreign = await AddAsync(CourseY, maxAttempts: 3);

        var forbidden = await _client.SendAsync(Start(StudentAId, foreign, Guid.NewGuid()));
        var missing = await _client.SendAsync(Start(StudentAId, Guid.NewGuid(), Guid.NewGuid()));

        Assert.That(forbidden.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(missing.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(await forbidden.Content.ReadAsStringAsync(), Is.EqualTo(await missing.Content.ReadAsStringAsync()));
        Assert.That(_factory.Attempts.CountFor(foreign, StudentAId), Is.EqualTo(0));
    }

    // ASN-05 acceptance on a direct call: knowing the ID of another group's assignment does not allow starting it.
    [Test]
    public async Task Start_GroupAssignment_AnotherGroupGetsSame403AsMissing_MemberStarts()
    {
        var group = Guid.NewGuid().ToString("D");
        var assignment = Guid.NewGuid();
        await _repository.AddAsync(new Assignment(
            assignment, CourseX.ToString("D"), "revision-1", null, Due, 3, AssignmentScope.Group, groupId: group));
        var membership = _factory.Services.GetRequiredService<InMemoryGroupMembership>();
        Assert.That(membership.Add(CourseX.ToString("D"), group, StudentAId).IsSuccess, Is.True);

        var otherGroup = await _client.SendAsync(Start(StudentBId, assignment, Guid.NewGuid()));
        var missing = await _client.SendAsync(Start(StudentBId, Guid.NewGuid(), Guid.NewGuid()));
        var member = await _client.SendAsync(Start(StudentAId, assignment, Guid.NewGuid()));

        Assert.That(otherGroup.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(await otherGroup.Content.ReadAsStringAsync(), Is.EqualTo(await missing.Content.ReadAsStringAsync()));
        Assert.That(_factory.Attempts.CountFor(assignment, StudentBId), Is.EqualTo(0));
        Assert.That(member.StatusCode, Is.EqualTo(HttpStatusCode.Created));
    }

    [TestCase(TeacherId)]
    [TestCase(OutsiderId)]
    public async Task Start_NotAStudentOfTheCourse_Gets403(string user)
    {
        var assignment = await AddAsync(CourseX, maxAttempts: 3);

        var response = await _client.SendAsync(Start(user, assignment, Guid.NewGuid()));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(_factory.Central.Drafts.Single().Details!["policyId"], Is.EqualTo("asn04.forbidden"));
    }

    [Test]
    public async Task Start_ExpiredAssignment_Returns409Unavailable()
    {
        var assignment = await AddAsync(CourseX, maxAttempts: 3, due: new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero));

        var response = await _client.SendAsync(Start(StudentAId, assignment, Guid.NewGuid()));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        Assert.That(await response.Content.ReadAsStringAsync(), Does.Contain("assignment_unavailable"));
        Assert.That(_factory.Attempts.CountFor(assignment, StudentAId), Is.EqualTo(0));
    }

    [Test]
    public async Task Start_ArchivedAssignment_Returns409Unavailable()
    {
        var assignment = await AddAsync(CourseX, maxAttempts: 3, status: AssignmentStatus.Archived);

        var response = await _client.SendAsync(Start(StudentAId, assignment, Guid.NewGuid()));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
    }

    [TestCase(null)]
    [TestCase("not-a-guid")]
    [TestCase("00000000-0000-0000-0000-000000000000")]
    public async Task Start_WithoutValidIdempotencyKey_Returns400(string? key)
    {
        var assignment = await AddAsync(CourseX, maxAttempts: 3);
        var request = Post($"/api/assignments/{assignment:D}/attempts", StudentAId);
        if (key is not null)
        {
            request.Headers.Add("Idempotency-Key", key);
        }

        var response = await _client.SendAsync(request);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(_factory.Attempts.CountFor(assignment, StudentAId), Is.EqualTo(0));
    }

    [TestCase(null)]
    [TestCase("99999999-0000-0000-0000-000000000099")]
    [TestCase(BlockedId)]
    public async Task Start_WithoutValidSession_Returns401(string? user)
    {
        var assignment = await AddAsync(CourseX, maxAttempts: 3);

        var response = await _client.SendAsync(Start(user, assignment, Guid.NewGuid()));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    // SEC-03: a state-changing request with a valid session cookie needs the CSRF token.
    [Test]
    public async Task Start_WithoutCsrfToken_Returns403_AndCreatesNothing()
    {
        var assignment = await AddAsync(CourseX, maxAttempts: 3);
        var request = Start(StudentAId, assignment, Guid.NewGuid());
        request.Headers.Remove("X-CSRF-TOKEN");

        var response = await _client.SendAsync(request);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(_factory.Attempts.CountFor(assignment, StudentAId), Is.EqualTo(0));
    }

    [Test]
    public async Task Start_MalformedAssignmentId_Returns404()
    {
        var request = Post("/api/assignments/not-a-guid/attempts", StudentAId);
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());

        var response = await _client.SendAsync(request);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
    }

    // ---------------------------------------------------------------- ASN-06: deadline extension

    [Test]
    public async Task Extend_TeacherOfCourse_Returns200_AndStoresChangeWithAuditEntry()
    {
        var assignment = await AddAsync(CourseX, maxAttempts: 3);

        var response = await _client.SendAsync(Extend(TeacherId, assignment, StudentAId, "2031-01-01T00:00:00Z"));
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(body.GetProperty("dueAtUtc").GetDateTimeOffset(), Is.EqualTo(new DateTimeOffset(2031, 1, 1, 0, 0, 0, TimeSpan.Zero)));
        Assert.That(body.GetProperty("previousDueAtUtc").GetDateTimeOffset(), Is.EqualTo(Due));
        Assert.That(response.Headers.CacheControl?.NoStore, Is.True);

        var saved = _factory.Deadlines.Saved.Single(s => s.Override.AssignmentId == assignment);
        Assert.That(saved.Override.ExtendedById, Is.EqualTo(TeacherId), "the actor comes from the session");
        Assert.That(saved.Audit.Outcome, Is.EqualTo(DeadlineExtensionAuditOutcome.Success));
    }

    // The successful extension is recorded by the store in its transaction (member 1), not by the API.
    [Test]
    public async Task Extend_Success_IsNotWrittenTwiceByTheApi()
    {
        var assignment = await AddAsync(CourseX, maxAttempts: 3);

        await _client.SendAsync(Extend(TeacherId, assignment, StudentAId, "2031-01-01T00:00:00Z"));

        Assert.That(_factory.Central.Drafts, Is.Empty);
    }

    [Test]
    public async Task Extend_StudentNotEnrolled_IsAuditedAsDeadlineExtendedFailure()
    {
        var assignment = await AddAsync(CourseX, maxAttempts: 3);

        await _client.SendAsync(Extend(TeacherId, assignment, OutsiderId, "2031-01-01T00:00:00Z"));

        var draft = _factory.Central.Drafts.Single();
        Assert.That(draft.EventType, Is.EqualTo(AuditEventTypes.AssignmentDeadlineExtended));
        Assert.That(draft.Outcome, Is.EqualTo(AuditOutcome.Failure));
        Assert.That(draft.CourseId, Is.EqualTo(CourseX));
        Assert.That(draft.Resource, Is.EqualTo(new AuditResourceRef(AuditResourceTypes.Account, OutsiderId)));
        Assert.That(draft.Details!["reasonCode"], Is.EqualTo("not_enrolled"));
    }

    [Test]
    public async Task Extend_SecondExtension_KeepsTheFirstAsPrevious()
    {
        var assignment = await AddAsync(CourseX, maxAttempts: 3);

        await _client.SendAsync(Extend(TeacherId, assignment, StudentAId, "2031-01-01T00:00:00Z"));
        var second = await _client.SendAsync(Extend(TeacherId, assignment, StudentAId, "2031-06-01T00:00:00+02:00"));
        var body = JsonDocument.Parse(await second.Content.ReadAsStringAsync()).RootElement;

        Assert.That(second.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(body.GetProperty("previousDueAtUtc").GetDateTimeOffset(),
            Is.EqualTo(new DateTimeOffset(2031, 1, 1, 0, 0, 0, TimeSpan.Zero)));
        Assert.That(body.GetProperty("dueAtUtc").GetDateTimeOffset(),
            Is.EqualTo(new DateTimeOffset(2031, 5, 31, 22, 0, 0, TimeSpan.Zero)));
    }

    // ASN-06 acceptance: only an authorized teacher can change the deadline.
    [TestCase(StudentAId)]
    [TestCase(ForeignTeacherId)]
    [TestCase(OutsiderId)]
    public async Task Extend_NotTeacherOfCourse_Returns403_SavesNothing_AndIsAudited(string user)
    {
        var assignment = await AddAsync(CourseX, maxAttempts: 3);

        var response = await _client.SendAsync(Extend(user, assignment, StudentAId, "2031-01-01T00:00:00Z"));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(await response.Content.ReadAsStringAsync(), Does.Contain("access_denied"));
        Assert.That(_factory.Deadlines.Saved.Any(s => s.Override.AssignmentId == assignment), Is.False);
        var draft = _factory.Central.Drafts.Single();
        Assert.That(draft.Details!["action"], Is.EqualTo("assignment.deadline.extend"));
        Assert.That(draft.Details["policyId"], Is.EqualTo("asn06.forbidden"));
    }

    [Test]
    public async Task Extend_UnknownAssignment_GetsSameAnswerAsForbidden()
    {
        var assignment = await AddAsync(CourseX, maxAttempts: 3);

        var forbidden = await _client.SendAsync(Extend(StudentAId, assignment, StudentAId, "2031-01-01T00:00:00Z"));
        var missing = await _client.SendAsync(Extend(TeacherId, Guid.NewGuid(), StudentAId, "2031-01-01T00:00:00Z"));

        Assert.That(missing.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(await missing.Content.ReadAsStringAsync(), Is.EqualTo(await forbidden.Content.ReadAsStringAsync()));
    }

    // The actor cannot be chosen by the client: unknown fields such as actorId or courseId are rejected.
    [TestCase("actorId")]
    [TestCase("courseId")]
    [TestCase("extendedById")]
    public async Task Extend_BodyWithActorOrCourse_Returns400_SavesNothing(string field)
    {
        var assignment = await AddAsync(CourseX, maxAttempts: 3);
        var request = Post($"/api/assignments/{assignment:D}/deadline-extensions", StudentAId);
        request.Content = Json(
            $$"""{"studentId":"{{StudentAId}}","newDueAtUtc":"2031-01-01T00:00:00Z","{{field}}":"{{TeacherId}}"}""");

        var response = await _client.SendAsync(request);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(_factory.Deadlines.Saved.Any(s => s.Override.AssignmentId == assignment), Is.False);
    }

    [TestCase("""{"studentId":"aaaaaaaa-0000-0000-0000-00000000000a","newDueAtUtc":"2031-01-01T00:00:00"}""")]
    [TestCase("""{"studentId":"aaaaaaaa-0000-0000-0000-00000000000a","newDueAtUtc":"tomorrow"}""")]
    [TestCase("""{"studentId":"aaaaaaaa-0000-0000-0000-00000000000a"}""")]
    [TestCase("""{"newDueAtUtc":"2031-01-01T00:00:00Z"}""")]
    [TestCase("""not json""")]
    [TestCase("""null""")]
    public async Task Extend_InvalidBody_Returns400(string json)
    {
        var assignment = await AddAsync(CourseX, maxAttempts: 3);
        var request = Post($"/api/assignments/{assignment:D}/deadline-extensions", TeacherId);
        request.Content = Json(json);

        var response = await _client.SendAsync(request);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(await response.Content.ReadAsStringAsync(), Does.Contain("invalid_input"));
    }

    [Test]
    public async Task Extend_TooLargeBody_Returns400()
    {
        var assignment = await AddAsync(CourseX, maxAttempts: 3);
        var request = Post($"/api/assignments/{assignment:D}/deadline-extensions", TeacherId);
        request.Content = Json($$"""{"studentId":"{{new string('a', 5000)}}","newDueAtUtc":"2031-01-01T00:00:00Z"}""");

        var response = await _client.SendAsync(request);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
    }

    [TestCase("2029-12-31T00:00:00Z")]  // earlier than the assignment deadline
    [TestCase("2030-01-01T00:00:00Z")]  // equal to it
    public async Task Extend_DeadlineNotLater_Returns400InvalidDeadline(string deadline)
    {
        var assignment = await AddAsync(CourseX, maxAttempts: 3);

        var response = await _client.SendAsync(Extend(TeacherId, assignment, StudentAId, deadline));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(await response.Content.ReadAsStringAsync(), Does.Contain("invalid_deadline"));
        Assert.That(_factory.Deadlines.Saved.Any(s => s.Override.AssignmentId == assignment), Is.False);
    }

    [Test]
    public async Task Extend_InvalidStudentId_Returns400InvalidStudent()
    {
        var assignment = await AddAsync(CourseX, maxAttempts: 3);

        var response = await _client.SendAsync(Extend(TeacherId, assignment, "bad id!", "2031-01-01T00:00:00Z"));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(await response.Content.ReadAsStringAsync(), Does.Contain("invalid_student"));
    }

    [Test]
    public async Task Extend_StudentNotEnrolled_Returns409()
    {
        var assignment = await AddAsync(CourseX, maxAttempts: 3);

        var response = await _client.SendAsync(Extend(TeacherId, assignment, OutsiderId, "2031-01-01T00:00:00Z"));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        Assert.That(await response.Content.ReadAsStringAsync(), Does.Contain("extension_rejected"));
    }

    [Test]
    public async Task Extend_ArchivedAssignment_Returns409()
    {
        var assignment = await AddAsync(CourseX, maxAttempts: 3, status: AssignmentStatus.Archived);

        var response = await _client.SendAsync(Extend(TeacherId, assignment, StudentAId, "2031-01-01T00:00:00Z"));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
    }

    [TestCase(null)]
    [TestCase("99999999-0000-0000-0000-000000000099")]
    [TestCase(BlockedId)]
    public async Task Extend_WithoutValidSession_Returns401(string? user)
    {
        var assignment = await AddAsync(CourseX, maxAttempts: 3);

        var response = await _client.SendAsync(Extend(user, assignment, StudentAId, "2031-01-01T00:00:00Z"));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [Test]
    public async Task Extend_WithoutCsrfToken_Returns403_SavesNothing()
    {
        var assignment = await AddAsync(CourseX, maxAttempts: 3);
        var request = Extend(TeacherId, assignment, StudentAId, "2031-01-01T00:00:00Z");
        request.Headers.Remove("X-CSRF-TOKEN");

        var response = await _client.SendAsync(request);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(_factory.Deadlines.Saved.Any(s => s.Override.AssignmentId == assignment), Is.False);
    }

    [Test]
    public async Task Extend_MalformedAssignmentId_Returns404()
    {
        var request = Post("/api/assignments/not-a-guid/deadline-extensions", TeacherId);
        request.Content = Json($$"""{"studentId":"{{StudentAId}}","newDueAtUtc":"2031-01-01T00:00:00Z"}""");

        var response = await _client.SendAsync(request);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
    }

    // ASN-06 with ASN-04 (member 2 connects the individual deadline to the start check): the extension is stored
    // for one student only and never changes the assignment or another student's deadline.
    [Test]
    public async Task Extend_AppliesToOneStudentOnly()
    {
        var assignment = await AddAsync(CourseX, maxAttempts: 3);

        await _client.SendAsync(Extend(TeacherId, assignment, StudentAId, "2031-01-01T00:00:00Z"));

        var stored = await _repository.GetByIdAsync(assignment);
        Assert.That(stored!.DueAtUtc, Is.EqualTo(Due));
        Assert.That(await _factory.Deadlines.GetAsync(assignment, StudentBId), Is.Null);
        Assert.That(await _factory.Deadlines.GetAsync(assignment, StudentAId), Is.Not.Null);
    }

    // ---------------------------------------------------------------- helpers

    private async Task<Guid> AddAsync(
        Guid course,
        int maxAttempts,
        DateTimeOffset? due = null,
        AssignmentStatus status = AssignmentStatus.Active)
    {
        var id = Guid.NewGuid();
        await _repository.AddAsync(new Assignment(
            id, course.ToString("D"), "revision-1", null, due ?? Due, maxAttempts, AssignmentScope.Course,
            status: status));
        return id;
    }

    private static HttpRequestMessage Start(string? user, Guid assignment, Guid key)
    {
        var request = Post($"/api/assignments/{assignment:D}/attempts", user);
        request.Headers.Add("Idempotency-Key", key.ToString("D"));
        return request;
    }

    private static HttpRequestMessage Extend(string? user, Guid assignment, string student, string deadline)
    {
        var request = Post($"/api/assignments/{assignment:D}/deadline-extensions", user);
        request.Content = Json(JsonSerializer.Serialize(new { studentId = student, newDueAtUtc = deadline }));
        return request;
    }

    private static HttpRequestMessage Post(string path, string? user)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path);
        if (user is not null)
        {
            request.Headers.Add("Cookie", $"{SessionCookie.Name}={user}");
        }

        request.Headers.Add("X-CSRF-TOKEN", CsrfValue);
        return request;
    }

    private static StringContent Json(string json) => new(json, Encoding.UTF8, "application/json");

    private static async Task<Guid> AttemptIdAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("attemptId").GetGuid();

    private static CourseRole RoleOf(Guid account, Guid course) =>
        (account.ToString("D"), course) switch
        {
            (StudentAId or StudentBId or BlockedId, var c) when c == CourseX => CourseRole.Student,
            (TeacherId, var c) when c == CourseX => CourseRole.Teacher,
            (ForeignTeacherId, var c) when c == CourseY => CourseRole.Teacher,
            _ => CourseRole.Unknown,
        };

    private static CourseRole RoleOf(string account, string course) =>
        Guid.TryParse(account, out var a) && Guid.TryParse(course, out var c) ? RoleOf(a, c) : CourseRole.Unknown;

    private sealed class HostFactory : WebApplicationFactory<Program>
    {
        private static readonly HashSet<string> KnownUsers =
            [StudentAId, StudentBId, OutsiderId, TeacherId, ForeignTeacherId, BlockedId];

        public FakeAttemptStore Attempts { get; } = new();
        public FakeDeadlineStore Deadlines { get; } = new();
        public RecordingAuditWriter Central { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.ConfigureLogging(logging => logging.ClearProviders());
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<ISessionManager>();
                services.AddSingleton<ISessionManager, TestSessionManager>();

                services.RemoveAll<IAccountStatusReader>();
                services.AddSingleton<IAccountStatusReader, TestAccounts>();

                services.RemoveAll<IMembershipReader>();
                services.AddSingleton<IMembershipReader, TestMemberships>();

                services.RemoveAll<IAntiforgery>();
                services.AddSingleton<IAntiforgery, HeaderAntiforgery>();

                services.RemoveAll<IAssignmentRepository>();
                services.AddSingleton<IAssignmentRepository, InMemoryAssignmentRepository>();

                // Central audit store (Team 12) replaced by a recorder; the adapter under test stays real.
                services.RemoveAll<IAuditWriter>();
                services.AddSingleton<IAuditWriter>(Central);

                // Ports of members 1 and 4.
                services.RemoveAll<IAttemptStore>();
                services.AddSingleton<IAttemptStore>(Attempts);
                services.RemoveAll<IDeadlineExtensionStore>();
                services.AddSingleton<IDeadlineExtensionStore>(Deadlines);
                services.RemoveAll<IStartAttemptAuthorization>();
                services.AddSingleton<IStartAttemptAuthorization, StudentOfCourseAuthorization>();
                services.RemoveAll<IDeadlineExtensionAuthorization>();
                services.AddSingleton<IDeadlineExtensionAuthorization, TeacherOfCourseAuthorization>();
            });
        }

        private sealed class TestSessionManager : ISessionManager
        {
            public Task<ValidateSession?> ValidateAsync(string token, CancellationToken ct = default) =>
                Task.FromResult(KnownUsers.Contains(token) && token != BlockedId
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

                var status = id == BlockedId ? AccountStatus.Blocked : AccountStatus.Active;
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
                var role = RoleOf(accountId, courseId);
                return ValueTask.FromResult<CourseMembership?>(role == CourseRole.Unknown
                    ? null
                    : new CourseMembership(
                        accountId, courseId, role, MembershipStatus.Active, new HashSet<string>(StringComparer.Ordinal)));
            }
        }
    }

    // CSRF double: the request token must be present in the header; the real antiforgery cryptography is
    // covered by the Identity tests (US-15).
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
                : throw new AntiforgeryValidationException("CSRF token missing.");
    }

    // Member 4 stand-in: an active student of the assignment's course may start (deny by default).
    private sealed class StudentOfCourseAuthorization : IStartAttemptAuthorization
    {
        public ValueTask<bool> CanStartAsync(string studentId, Guid assignmentId, string courseId,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(RoleOf(studentId, courseId) == CourseRole.Student);
    }

    // Member 4 stand-in: only a teacher of the assignment's course may extend (deny by default).
    private sealed class TeacherOfCourseAuthorization : IDeadlineExtensionAuthorization
    {
        public ValueTask<bool> CanExtendAsync(string actorId, Guid assignmentId, string courseId,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(RoleOf(actorId, courseId) == CourseRole.Teacher);
    }

    // Member 1 stand-in with the IAttemptStore contract: limit and idempotency in one locked step.
    public sealed class FakeAttemptStore : IAttemptStore
    {
        private readonly object _sync = new();
        private readonly Dictionary<(string StudentId, Guid RequestId), Guid> _byRequest = new();
        private readonly Dictionary<(Guid AssignmentId, string StudentId), int> _counts = new();

        public int CountFor(Guid assignmentId, string studentId)
        {
            lock (_sync)
            {
                return _counts.TryGetValue((assignmentId, studentId), out var count) ? count : 0;
            }
        }

        public ValueTask<Guid?> TryStartAsync(Guid assignmentId, string studentId, string publishedLabRevisionId,
            int maxAttempts, Guid requestId, CancellationToken cancellationToken = default)
        {
            lock (_sync)
            {
                if (_byRequest.TryGetValue((studentId, requestId), out var existing))
                {
                    return ValueTask.FromResult<Guid?>(existing);
                }

                var count = _counts.TryGetValue((assignmentId, studentId), out var c) ? c : 0;
                if (count >= maxAttempts)
                {
                    return ValueTask.FromResult<Guid?>(null);
                }

                var id = Guid.NewGuid();
                _counts[(assignmentId, studentId)] = count + 1;
                _byRequest[(studentId, requestId)] = id;
                return ValueTask.FromResult<Guid?>(id);
            }
        }
    }

    // Member 1 stand-in with the IDeadlineExtensionStore contract: both or neither, stale save rejected.
    public sealed class FakeDeadlineStore : IDeadlineExtensionStore
    {
        private readonly object _sync = new();
        private readonly Dictionary<(Guid, string), StudentDeadlineOverride> _current = new();

        public List<(StudentDeadlineOverride Override, DeadlineExtensionAuditEntry Audit)> Saved { get; } = new();

        public ValueTask<StudentDeadlineOverride?> GetAsync(Guid assignmentId, string studentId,
            CancellationToken cancellationToken = default)
        {
            lock (_sync)
            {
                return ValueTask.FromResult(_current.TryGetValue((assignmentId, studentId), out var value) ? value : null);
            }
        }

        public ValueTask<DeadlineSaveOutcome> SaveAsync(StudentDeadlineOverride deadlineOverride, DeadlineExtensionAuditEntry auditEntry,
            CancellationToken cancellationToken = default)
        {
            lock (_sync)
            {
                var key = (deadlineOverride.AssignmentId, deadlineOverride.StudentId);
                if (_current.TryGetValue(key, out var stored) && stored.DueAtUtc != deadlineOverride.PreviousDueAtUtc)
                {
                    return ValueTask.FromResult(DeadlineSaveOutcome.Conflict);
                }

                _current[key] = deadlineOverride;
                Saved.Add((deadlineOverride, auditEntry));
            }

            return ValueTask.FromResult(DeadlineSaveOutcome.Saved);
        }
    }

    public sealed class RecordingAuditWriter : IAuditWriter
    {
        private readonly object _sync = new();
        private readonly List<AuditEventDraft> _drafts = new();

        public IReadOnlyList<AuditEventDraft> Drafts
        {
            get
            {
                lock (_sync)
                {
                    return _drafts.ToList();
                }
            }
        }

        public void Clear()
        {
            lock (_sync)
            {
                _drafts.Clear();
            }
        }

        public ValueTask<AuditWriteResult> WriteAsync(AuditEventDraft draft, CancellationToken cancellationToken = default)
        {
            lock (_sync)
            {
                _drafts.Add(draft);
            }

            return ValueTask.FromResult(AuditWriteResult.Recorded(Guid.NewGuid()));
        }
    }
}
