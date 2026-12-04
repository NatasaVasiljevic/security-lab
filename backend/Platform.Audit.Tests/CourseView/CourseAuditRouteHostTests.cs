using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using Platform.Access.Domain.Enums;
using Platform.Access.Middleware;
using Platform.Api.Modules.Audit;
using Platform.Audit.Contracts;
using Platform.Audit.Tests.Authorization;
using static Platform.Audit.Tests.Authorization.AuditAuthorizationExamples;

namespace Platform.Audit.Tests.CourseView;

/// <summary>
/// AUD-06 (S-14) through the real Platform.Api host and the route on main
/// (<see cref="CourseAuditEventsEndpoint"/> over S-15). Subject and memberships are test-only
/// (see <see cref="CourseAuditRouteHostFactory"/>); everything between them is the production path.
/// </summary>
[TestFixture]
public sealed class CourseAuditRouteHostTests
{
    private static readonly Guid CourseM = Guid.Parse("cccccccc-cccc-4ccc-8ccc-cccccccccccc");
    private static string Teacher => TeacherId.ToString("D");

    private static async Task<HttpResponseMessage> Get(
        CourseAuditRouteHostFactory factory, Guid course, string? subject, string query = "") =>
        await GetPath(factory, CourseAuditEventsEndpoint.For(course) + query, subject);

    private static async Task<HttpResponseMessage> GetPath(CourseAuditRouteHostFactory factory, string path, string? subject)
    {
        using var client = factory.CreateClient();
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (subject is not null)
            request.Headers.Add(HeaderTestSubjectProvider.HeaderName, subject);
        return await client.SendAsync(request);
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.Clone();
    }

    private static string[] Errors(JsonElement problem) => problem.GetProperty("errors").EnumerateArray()
        .Select(error => error.GetProperty("field").GetString() + ":" + error.GetProperty("code").GetString())
        .ToArray();

    private static CourseAuditRouteHostFactory WithTeacherOfK(
        ScriptedCourseAuditEventReader? reader = null, ValidatingTrustedAuditWriter? writer = null)
    {
        var factory = new CourseAuditRouteHostFactory { Reader = reader, Writer = writer };
        factory.Memberships.Set(AuditAuthorizationExamples.Membership(CourseRole.Teacher));
        return factory;
    }

    [Test]
    public void Route_DeclaresAuditReadOnTheRouteCourse_AndIsMappedOnce()
    {
        using var factory = WithTeacherOfK();
        var endpoints = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(candidate => candidate.RoutePattern.RawText == CourseAuditEventsEndpoint.Pattern)
            .ToArray();
        var requirement = endpoints.Single().Metadata.GetMetadata<IAccessRequirementMetadata>();

        Assert.Multiple(() =>
        {
            Assert.That(endpoints, Has.Length.EqualTo(1), "One mapping of the AUD-06 route (S-14 and S-15 joined).");
            Assert.That(requirement?.Action, Is.EqualTo("audit.events.read"));
            Assert.That(requirement?.ResourceType, Is.EqualTo("course"));
            Assert.That(requirement?.IdRouteParam, Is.EqualTo("courseId"));
        });
    }

    [Test]
    public async Task Anonymous_Gets401_WithoutEventsOrRead()
    {
        var reader = new ScriptedCourseAuditEventReader();
        using var factory = WithTeacherOfK(reader);

        using var response = await Get(factory, CourseK, subject: null);
        var text = await response.Content.ReadAsStringAsync();

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(text, Does.Not.Contain("items"));
            Assert.That(reader.Queries, Is.Empty);
        });
    }

    [Test]
    public async Task TeacherOfK_Gets200_WithTheAllowlistedPage_AndExactlyOneViewRecord()
    {
        var reader = new ScriptedCourseAuditEventReader();
        var writer = new ValidatingTrustedAuditWriter();
        using var factory = WithTeacherOfK(reader, writer);

        using var response = await Get(factory, CourseK, Teacher,
            "?type=access.denied&outcome=denied&from=2026-11-01T00:00:00Z&to=2026-11-08T00:00:00Z&page=1&pageSize=50");
        var body = await Json(response);
        var item = body.GetProperty("items")[0];
        var read = reader.Queries.Single();
        var view = writer.Written.Single(entry => entry.Draft.EventType == AuditEventTypes.AuditEventsViewed);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(response.Headers.CacheControl?.NoStore, Is.True);
            Assert.That(read.CourseId, Is.EqualTo(CourseK));
            Assert.That(read.EventType, Is.EqualTo("access.denied"));
            Assert.That(read.Outcome, Is.EqualTo(AuditOutcome.Denied));
            Assert.That((read.Page, read.PageSize), Is.EqualTo((1, 50)));
            Assert.That(item.EnumerateObject().Select(p => p.Name), Is.EquivalentTo(new[]
            {
                "id", "occurredAt", "eventType", "outcome", "actorKind", "actorId", "resourceType", "resourceId",
                "correlationId"
            }));
            Assert.That(item.GetProperty("outcome").GetString(), Is.EqualTo("denied"));
            Assert.That(body.GetProperty("hasNextPage").GetBoolean(), Is.False);
            Assert.That(body.TryGetProperty("total", out _), Is.False, "No total count (AUD-06, D5).");

            Assert.That(writer.Views, Has.Count.EqualTo(1), "S-15 records the view once; S-14 adds no second record.");
            Assert.That(view.Draft.CourseId, Is.EqualTo(CourseK));
            Assert.That(view.Context.Actor, Is.EqualTo(AuditActor.ForUser(TeacherId)));
            Assert.That(view.Context.CorrelationId, Is.EqualTo(response.Headers.GetValues("X-Correlation-ID").Single()));
            Assert.That(view.Draft.Details, Is.EquivalentTo(new Dictionary<string, string>
            {
                ["filterType"] = "access.denied",
                ["filterOutcome"] = "denied",
                ["filterFrom"] = "2026-11-01T00:00:00.0000000Z",
                ["filterTo"] = "2026-11-08T00:00:00.0000000Z",
                ["resultCount"] = "1"
            }));
        });
    }

    [Test]
    public async Task TeacherOfK_Gets403_ForL_LooksLikeAnUnknownCourse_AndNothingIsReadOrRecorded()
    {
        var reader = new ScriptedCourseAuditEventReader();
        var writer = new ValidatingTrustedAuditWriter();
        using var factory = WithTeacherOfK(reader, writer);
        factory.Memberships.Set(AuditAuthorizationExamples.Membership(CourseRole.Teacher, accountId: OtherAccountId, courseId: CourseL));

        using var existing = await Get(factory, CourseL, Teacher);
        using var unknown = await Get(factory, CourseM, Teacher);
        var existingBody = await Json(existing);
        var unknownBody = await Json(unknown);

        Assert.Multiple(() =>
        {
            Assert.That(existing.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(unknown.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(existingBody.GetProperty("title").GetString(), Is.EqualTo(unknownBody.GetProperty("title").GetString()));
            Assert.That(existingBody.EnumerateObject().Select(p => p.Name),
                Is.EquivalentTo(unknownBody.EnumerateObject().Select(p => p.Name)));
            Assert.That(reader.Queries, Is.Empty);
            Assert.That(writer.Views, Is.Empty);
        });
    }

    [Test]
    public async Task CallerWithoutTheRight_Gets403_EvenWithInvalidOrRepeatedFilters()
    {
        // The Access middleware decides first: an outsider learns nothing from filter validation.
        var reader = new ScriptedCourseAuditEventReader();
        using var factory = WithTeacherOfK(reader);

        using var invalid = await Get(factory, CourseL, Teacher, "?page=0&type=nope");
        using var repeated = await Get(factory, CourseL, Teacher, "?page=1&page=2");

        Assert.Multiple(() =>
        {
            Assert.That(invalid.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(repeated.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(reader.Queries, Is.Empty);
        });
    }

    [Test]
    public async Task QueryStringCourse_IsIgnored_OnlyTheRouteCourseIsAuthorized()
    {
        // A teacher of K cannot reach L by adding a course filter of their own.
        var reader = new ScriptedCourseAuditEventReader();
        using var factory = WithTeacherOfK(reader);

        using var response = await Get(factory, CourseL, Teacher, $"?courseId={CourseK:D}");

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(reader.Queries, Is.Empty);
        });
    }

    [TestCase("/api/courses/not-a-guid/audit-events")]
    [TestCase("/api/courses/aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa'--/audit-events")]
    public async Task MalformedCourseId_IsNotRouted_AndNoMembershipIsRead(string path)
    {
        using var factory = WithTeacherOfK();

        using var response = await GetPath(factory, path, Teacher);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(factory.Memberships.Calls, Is.Zero);
        });
    }

    [TestCase("?page=0", "page:OutOfRange")]
    [TestCase("?pageSize=0", "pageSize:OutOfRange")]
    [TestCase("?pageSize=101", "pageSize:OutOfRange")]
    [TestCase("?page=102&pageSize=100", "page:OutOfRange")]
    [TestCase("?page=abc", "page:InvalidFormat")]
    [TestCase("?from=2026-11-08T00:00:00Z&to=2026-11-08T00:00:00Z", "range:OutOfRange")]
    [TestCase("?from=2026-11-08T00:00:00Z&to=2026-11-01T00:00:00Z", "range:OutOfRange")]
    [TestCase("?from=2026-10-01T00:00:00Z&to=2026-11-02T00:00:00Z", "range:OutOfRange")]
    [TestCase("?from=2026-11-01", "from:InvalidFormat")]
    [TestCase("?type=unknown.event", "type:UnknownValue")]
    [TestCase("?outcome=Denied", "outcome:UnknownValue")]
    [TestCase("?actorId=not-a-guid", "actorId:InvalidFormat")]
    [TestCase("?correlationId=a%20b", "correlationId:InvalidFormat")]
    [TestCase("?type=access.denied&type=auth.login", "type:InvalidFormat")]
    public async Task InvalidFilter_Gets400_WithFieldAndCode_AndNothingIsReadOrRecorded(string query, string expected)
    {
        var reader = new ScriptedCourseAuditEventReader();
        var writer = new ValidatingTrustedAuditWriter();
        using var factory = WithTeacherOfK(reader, writer);

        using var response = await Get(factory, CourseK, Teacher, query);
        var body = await Json(response);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(response.Headers.CacheControl?.NoStore, Is.True);
            Assert.That(Errors(body), Is.EqualTo(new[] { expected }));
            Assert.That(body.TryGetProperty("items", out _), Is.False);
            Assert.That(reader.Queries, Is.Empty);
            Assert.That(writer.Views, Is.Empty);
        });
    }

    [TestCase("?pageSize=1")]
    [TestCase("?pageSize=100")]
    [TestCase("?page=101&pageSize=100")]
    [TestCase("?from=2026-10-01T00:00:00Z&to=2026-11-01T00:00:00Z")]
    [TestCase("?from=2026-11-01T01:00:00%2B01:00&to=2026-11-02T00:00:00Z")]
    public async Task BoundaryValues_PassValidation_AndReachTheReader(string query)
    {
        var reader = new ScriptedCourseAuditEventReader();
        using var factory = WithTeacherOfK(reader, new ValidatingTrustedAuditWriter());

        using var response = await Get(factory, CourseK, Teacher, query);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(reader.Queries, Has.Count.EqualTo(1));
        });
    }

    [Test]
    public async Task HostileFilterValues_AreNeverEchoed_InTheResponseOrTheLog()
    {
        using var factory = WithTeacherOfK();

        using var response = await Get(factory, CourseK, Teacher,
            "?type=%3Cscript%3Ealert(1)%3C%2Fscript%3E&actorId=1'%20OR%20'1'%3D'1");
        var text = await response.Content.ReadAsStringAsync();

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(text, Does.Not.Contain("script").And.Not.Contain("OR"));
            Assert.That(factory.Logs.AllText, Does.Not.Contain("<script>").And.Not.Contain("' OR '"));
        });
    }

    [Test]
    public async Task StorageDown_Gets503_WithoutDataOrInternalDetails()
    {
        // No scripted reader: the real PostgreSQL reader meets a closed port.
        var writer = new ValidatingTrustedAuditWriter();
        using var factory = WithTeacherOfK(writer: writer);

        using var response = await Get(factory, CourseK, Teacher);
        var text = await response.Content.ReadAsStringAsync();

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
            Assert.That(response.Headers.CacheControl?.NoStore, Is.True);
            Assert.That(text, Does.Not.Contain("items").And.Not.Contain("Npgsql").And.Not.Contain("127.0.0.1"));
            Assert.That(writer.Views, Is.Empty, "A failed read is not a view.");
        });
    }

    [TestCase(false, TestName = "ViewRecordUnavailable_Gets503_AndNoEventIsSent")]
    [TestCase(true, TestName = "ViewRecordWriterThrows_Gets503_AndNoEventIsSent")]
    public async Task ViewRecordFails_Gets503_AndNoEventIsSent(bool throws)
    {
        var writer = new ValidatingTrustedAuditWriter
        {
            Handler = (draft, _, _) => draft.EventType != AuditEventTypes.AuditEventsViewed
                ? ValueTask.FromResult(AuditWriteResult.Recorded(Guid.NewGuid()))
                : throws
                    ? throw new InvalidOperationException("Host=db;Password=s3cret")
                    : ValueTask.FromResult(AuditWriteResult.Unavailable())
        };
        using var factory = WithTeacherOfK(new ScriptedCourseAuditEventReader(), writer);

        using var response = await Get(factory, CourseK, Teacher);
        var text = await response.Content.ReadAsStringAsync();

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
            Assert.That(text, Does.Not.Contain(ScriptedCourseAuditEventReader.EventId.ToString()));
            Assert.That(text, Does.Not.Contain("items").And.Not.Contain("s3cret"));
            Assert.That(factory.Logs.AllText, Does.Not.Contain("s3cret"));
        });
    }

    [Test]
    public async Task RevokedMembership_AppliesFromTheNextRequest()
    {
        using var factory = WithTeacherOfK(new ScriptedCourseAuditEventReader(), new ValidatingTrustedAuditWriter());

        using var before = await Get(factory, CourseK, Teacher);
        factory.Memberships.Set(AuditAuthorizationExamples.Membership(CourseRole.Teacher) with { Status = MembershipStatus.Left });
        using var after = await Get(factory, CourseK, Teacher);

        Assert.Multiple(() =>
        {
            Assert.That(before.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(after.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        });
    }

    [TestCase(new string[0], HttpStatusCode.Forbidden, TestName = "Assistant_WithoutDelegation_Gets403")]
    [TestCase(new[] { "attempt.review" }, HttpStatusCode.Forbidden, TestName = "Assistant_WithAnotherDelegation_Gets403")]
    [TestCase(new[] { "audit.events.read" }, HttpStatusCode.OK, TestName = "Assistant_WithAuditReadDelegation_Gets200")]
    public async Task Assistant_NeedsTheExactDelegation(string[] delegated, HttpStatusCode expected)
    {
        using var factory = new CourseAuditRouteHostFactory
        {
            Reader = new ScriptedCourseAuditEventReader(),
            Writer = new ValidatingTrustedAuditWriter()
        };
        factory.Memberships.Set(AuditAuthorizationExamples.Membership(CourseRole.Assistant, delegatedActions: delegated));

        using var response = await Get(factory, CourseK, Teacher);

        Assert.That(response.StatusCode, Is.EqualTo(expected));
    }

    [Test]
    public async Task StudentAndBlockedTeacher_Get403()
    {
        var reader = new ScriptedCourseAuditEventReader();
        using var factory = new CourseAuditRouteHostFactory { Reader = reader };
        factory.Memberships.Set(AuditAuthorizationExamples.Membership(CourseRole.Student));
        factory.Memberships.Set(AuditAuthorizationExamples.Membership(CourseRole.Teacher, accountId: OtherAccountId));

        using var student = await Get(factory, CourseK, Teacher);
        using var blocked = await Get(factory, CourseK, "blocked:" + OtherAccountId.ToString("D"));

        Assert.Multiple(() =>
        {
            Assert.That(student.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(blocked.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(reader.Queries, Is.Empty);
        });
    }

    [Test]
    public async Task WithoutTestSession_TheSessionCheckStillApplies()
    {
        // The production session middleware stays active: no valid session cookie, no data.
        var reader = new ScriptedCourseAuditEventReader();
        using var factory = WithTeacherOfK(reader, new ValidatingTrustedAuditWriter());
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Remove("Cookie");
        var request = new HttpRequestMessage(HttpMethod.Get, CourseAuditEventsEndpoint.For(CourseK));
        request.Headers.Add(HeaderTestSubjectProvider.HeaderName, Teacher);

        using var response = await client.SendAsync(request);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(reader.Queries, Is.Empty);
        });
    }
}
