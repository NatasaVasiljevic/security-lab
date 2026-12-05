using System.Net;
using System.Text.Json;
using NUnit.Framework;
using Platform.Access.Domain.Enums;
using Platform.Api.Modules.Audit;
using Platform.Audit.Tests.Authorization;
using static Platform.Audit.Tests.Authorization.AuditAuthorizationExamples;

namespace Platform.Audit.Tests.CourseView;

/// <summary>
/// SEC-04 (S-14) on the course audit route of main, through the real Platform.Api host. The limit is set
/// low per host; the window is long enough that no permit returns during a test.
/// </summary>
[TestFixture]
public sealed class CourseAuditRateLimitHostTests
{
    private static string Teacher => TeacherId.ToString("D");
    private static string Other => OtherAccountId.ToString("D");

    private static async Task<HttpResponseMessage> Get(
        CourseAuditRouteHostFactory factory, Guid course, string subject, string query = "")
    {
        using var client = factory.CreateClient();
        var request = new HttpRequestMessage(HttpMethod.Get, CourseAuditEventsEndpoint.For(course) + query);
        request.Headers.Add(HeaderTestSubjectProvider.HeaderName, subject);
        return await client.SendAsync(request);
    }

    private static CourseAuditRouteHostFactory Host(
        int permits, ScriptedCourseAuditEventReader reader, ValidatingTrustedAuditWriter? writer = null) =>
        new() { Reader = reader, Writer = writer ?? new ValidatingTrustedAuditWriter(), RateLimitPermits = permits };

    [Test]
    public async Task OverTheLimit_Gets429_WithRetryAfter_AndNoReadNoViewRecordNoData()
    {
        var reader = new ScriptedCourseAuditEventReader();
        var writer = new ValidatingTrustedAuditWriter();
        using var factory = Host(2, reader, writer);
        factory.Memberships.Set(AuditAuthorizationExamples.Membership(CourseRole.Teacher));

        using var first = await Get(factory, CourseK, Teacher);
        using var second = await Get(factory, CourseK, Teacher);
        using var limited = await Get(factory, CourseK, Teacher);
        var text = await limited.Content.ReadAsStringAsync();
        using var problem = JsonDocument.Parse(text);
        var logs = factory.Logs.Entries
            .Where(entry => entry.EventId.Id == CourseAuditEventsEndpoint.RateLimitedEventId)
            .ToArray();

        Assert.Multiple(() =>
        {
            Assert.That(first.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(second.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(limited.StatusCode, Is.EqualTo(HttpStatusCode.TooManyRequests));
            Assert.That(limited.Content.Headers.ContentType?.MediaType, Is.EqualTo("application/problem+json"));
            Assert.That(limited.Headers.CacheControl?.NoStore, Is.True);
            Assert.That(limited.Headers.RetryAfter?.Delta?.TotalSeconds, Is.GreaterThanOrEqualTo(1));
            Assert.That(problem.RootElement.GetProperty("correlationId").GetString(),
                Is.EqualTo(limited.Headers.GetValues("X-Correlation-ID").Single()));
            Assert.That(text, Does.Not.Contain("items"));
            Assert.That(text, Does.Not.Contain(Teacher));
            Assert.That(reader.Queries, Has.Count.EqualTo(2), "The refused request never reaches S-15 or storage.");
            Assert.That(writer.Views, Has.Count.EqualTo(2), "A refused request is not a view.");
            Assert.That(logs, Has.Length.EqualTo(1));
            Assert.That(logs[0].Text, Does.Not.Contain(Teacher));
        });
    }

    [Test]
    public async Task TheLimit_IsPerAccount_AndNotMultipliedByAskingForAnotherCourse()
    {
        using var factory = Host(1, new ScriptedCourseAuditEventReader());
        factory.Memberships.Set(AuditAuthorizationExamples.Membership(CourseRole.Teacher));
        factory.Memberships.Set(AuditAuthorizationExamples.Membership(CourseRole.Teacher, courseId: CourseL));
        factory.Memberships.Set(AuditAuthorizationExamples.Membership(CourseRole.Teacher, accountId: OtherAccountId));

        using var teacherK = await Get(factory, CourseK, Teacher);
        using var teacherL = await Get(factory, CourseL, Teacher);
        using var otherTeacher = await Get(factory, CourseK, Other);

        Assert.Multiple(() =>
        {
            Assert.That(teacherK.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(teacherL.StatusCode, Is.EqualTo(HttpStatusCode.TooManyRequests));
            Assert.That(otherTeacher.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        });
    }

    [Test]
    public async Task RefusedCallers_AlwaysGetTheSameDenial_AndDoNotUseUpTheTeachersLimit()
    {
        using var factory = Host(1, new ScriptedCourseAuditEventReader());
        factory.Memberships.Set(AuditAuthorizationExamples.Membership(CourseRole.Teacher));

        // Other has no membership in K: three tries, three identical 403s, never 429.
        var denials = new List<HttpStatusCode>();
        for (var attempt = 0; attempt < 3; attempt++)
        {
            using var denied = await Get(factory, CourseK, Other);
            denials.Add(denied.StatusCode);
        }

        using var teacher = await Get(factory, CourseK, Teacher);

        Assert.Multiple(() =>
        {
            Assert.That(denials, Is.All.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(teacher.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        });
    }

    [Test]
    public async Task RequestsWithRefusedFilters_CountTowardsTheLimit()
    {
        var reader = new ScriptedCourseAuditEventReader();
        using var factory = Host(1, reader);
        factory.Memberships.Set(AuditAuthorizationExamples.Membership(CourseRole.Teacher));

        using var invalid = await Get(factory, CourseK, Teacher, "?page=1&page=2");
        using var valid = await Get(factory, CourseK, Teacher);

        Assert.Multiple(() =>
        {
            Assert.That(invalid.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(valid.StatusCode, Is.EqualTo(HttpStatusCode.TooManyRequests));
            Assert.That(reader.Queries, Is.Empty);
        });
    }
}
