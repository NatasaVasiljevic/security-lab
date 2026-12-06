using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.AspNetCore.Http;
using Platform.Api.Middleware;
using Platform.Api.Modules.Assignments.Commands;
using Platform.AssignmentOverview.Infrastructure;
using Platform.AssignmentPrerequisites.Contracts;
using Platform.AssignmentPrerequisites.Domain;

namespace Platform.MyAssignments.Tests;

// ASN-07 (R-1, R-3): otkaz zavisnosti (baza preduslova, izvor ishoda) daje 503 bez detalja i u Developmentu,
// gde bi inače stranica sa greškom otkrila tip izuzetka, poruku sa hostom i portom baze i stack trace.
// Ništa se ne upisuje: ni preduslov ni pokušaj.
[TestFixture]
public sealed class DependencyFailureHttpTests
{
    private const string Course = DevelopmentAssignmentData.CourseOib;

    // Poruka kakvu daje Npgsql kada baza ne odgovara; ne sme da se pojavi u odgovoru.
    private const string DatabaseMessage = "Failed to connect to 127.0.0.1:5432 (Host=127.0.0.1;Port=5432)";

    private static IEnumerable<TestCaseData> TeacherRequests()
    {
        yield return new TestCaseData("GET").SetName("TeacherApi_Get_StoreDown_Returns503WithoutDetails");
        yield return new TestCaseData("POST").SetName("TeacherApi_Post_StoreDown_Returns503WithoutDetails");
        yield return new TestCaseData("DELETE").SetName("TeacherApi_Delete_StoreDown_Returns503WithoutDetails");
    }

    [TestCaseSource(nameof(TeacherRequests))]
    public async Task TeacherApi_StoreDown_Returns503WithoutDetails(string method)
    {
        using var factory = new PrerequisiteTestHost("Development", teacherOfEveryCourse: true, configure: services =>
        {
            services.RemoveAll<IAssignmentPrerequisiteStore>();
            services.AddSingleton<IAssignmentPrerequisiteStore, DownPrerequisiteStore>();
        });
        using var client = factory.CreateClient();

        using var request = method switch
        {
            "POST" => PrerequisiteTestHost.AddPrerequisite(
                PrerequisiteTestHost.Teacher, Course,
                DevelopmentLockData.LockedAssignmentId, DevelopmentAssignmentData.OibAssignmentId),
            "DELETE" => PrerequisiteTestHost.RemovePrerequisite(
                PrerequisiteTestHost.Teacher, Course,
                DevelopmentLockData.LockedAssignmentId, DevelopmentAssignmentData.OibAssignmentId),
            _ => PrerequisiteTestHost.Request(
                HttpMethod.Get, PrerequisiteTestHost.Teacher, PrerequisiteTestHost.PrerequisitesPath(Course))
        };

        var response = await client.SendAsync(request);

        await AssertServiceUnavailableWithoutDetailsAsync(response);
    }

    [Test]
    public async Task StartAttempt_OutcomeSourceTimesOut_Returns503WithoutDetails_AndCreatesNoAttempt()
    {
        using var factory = new PrerequisiteTestHost("Development", configure: services =>
        {
            services.RemoveAll<IAttemptOutcomeReader>();
            services.AddSingleton<IAttemptOutcomeReader, TimingOutOutcomeReader>();
        });
        using var client = factory.CreateClient();
        var attempts = factory.Services.GetRequiredService<DevelopmentAttemptStore>();

        var response = await client.SendAsync(PrerequisiteTestHost.StartAttempt(
            PrerequisiteTestHost.Student, DevelopmentLockData.LockedAssignmentId));

        await AssertServiceUnavailableWithoutDetailsAsync(response);
        Assert.That(attempts.CountFor(DevelopmentLockData.LockedAssignmentId, PrerequisiteTestHost.Student), Is.EqualTo(0));
    }

    // Obrađivač važi samo za rute ASN-02 / ASN-07; rute drugih timova zadržavaju svoje rukovanje greškama.
    [TestCase("/api/me/assignments", true)]
    [TestCase("/api/assignments/a0000000-0000-0000-0000-000000000004/attempts", true)]
    [TestCase("/api/courses/oib/assignment-prerequisites", true)]
    [TestCase("/api/courses/oib/assignment-prerequisites/a/b", true)]
    [TestCase("/api/courses/oib", false)]
    [TestCase("/api/courses/oib/members", false)]
    [TestCase("/api/assignments/a0000000-0000-0000-0000-000000000004/deadline-extensions", false)]
    [TestCase("/api/laboratories", false)]
    [TestCase("/api/me", false)]
    public void Handler_AppliesOnlyToAssignmentRoutes(string path, bool expected)
    {
        Assert.That(UnhandledExceptionResponse.AppliesTo(new PathString(path)), Is.EqualTo(expected));
    }

    private static async Task AssertServiceUnavailableWithoutDetailsAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable), body);
        Assert.That(response.Content.Headers.ContentType?.MediaType, Is.EqualTo("application/json"));
        Assert.That(response.Headers.CacheControl?.NoStore, Is.True);

        using var json = JsonDocument.Parse(body);
        Assert.That(json.RootElement.GetProperty("error").GetString(), Is.EqualTo("service_unavailable"));
        Assert.That(json.RootElement.GetProperty("correlationId").GetString(), Is.Not.Empty);
        Assert.That(json.RootElement.EnumerateObject().Count(), Is.EqualTo(2));

        Assert.Multiple(() =>
        {
            Assert.That(body, Does.Not.Contain("Exception"));
            Assert.That(body, Does.Not.Contain("127.0.0.1"));
            Assert.That(body, Does.Not.Contain("5432"));
            Assert.That(body, Does.Not.Contain(" at "));
        });
    }

    // Glumi nedostupnu bazu preduslova.
    private sealed class DownPrerequisiteStore : IAssignmentPrerequisiteStore
    {
        public ValueTask<IReadOnlyList<AssignmentPrerequisite>> GetForCourseAsync(
            string courseId, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException(DatabaseMessage);

        public ValueTask<IReadOnlyList<AssignmentPrerequisite>> GetForAssignmentAsync(
            Guid assignmentId, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException(DatabaseMessage);

        public ValueTask<AddPrerequisiteOutcome> AddAsync(
            AssignmentPrerequisite prerequisite, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException(DatabaseMessage);

        public ValueTask<bool> RemoveAsync(
            Guid assignmentId, Guid requiredAssignmentId, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException(DatabaseMessage);
    }

    // Glumi izvor ishoda pokušaja (ATT/EVAL) koji ne odgovori na vreme.
    private sealed class TimingOutOutcomeReader : IAttemptOutcomeReader
    {
        public ValueTask<IReadOnlyList<AttemptOutcomeSnapshot>> GetForStudentAsync(
            string studentId,
            IReadOnlyCollection<Guid> assignmentIds,
            CancellationToken cancellationToken = default) =>
            throw new TimeoutException("Outcome source did not answer.");
    }
}
