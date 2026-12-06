using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Platform.AssignmentOverview.Infrastructure;
using Platform.AssignmentPrerequisites.Contracts;
using Platform.Assignments.Contracts;
using Platform.Assignments.Domain.Enums;
using Platform.Assignments.Domain.Models;

namespace Platform.MyAssignments.Tests;

// ASN-07: nastavnik kursa postavlja preduslove kroz pravi HTTP pipeline (sesija, CSRF, centralni Access,
// endpoint, katalog i isto skladište koje čitaju lista i start). Zamenjeni su samo sesija, status naloga i CSRF.
[TestFixture]
public sealed class AssignmentPrerequisiteEndpointsTests
{
    private const string Teacher = PrerequisiteTestHost.Teacher;
    private const string Student = PrerequisiteTestHost.Student;

    private static readonly DateTimeOffset Due = new(2027, 1, 31, 22, 59, 0, TimeSpan.Zero);

    private PrerequisiteTestHost _factory = null!;
    private HttpClient _client = null!;
    private IAssignmentRepository _assignments = null!;
    private IAssignmentPrerequisiteStore _store = null!;

    [OneTimeSetUp]
    public void SetUp()
    {
        _factory = new PrerequisiteTestHost("Development");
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

        var add = await _client.SendAsync(PrerequisiteTestHost.AddPrerequisite(Teacher, DevelopmentAssignmentData.CourseOib,
            assignment, DevelopmentAssignmentData.OibAssignmentId));

        Assert.That(add.StatusCode, Is.EqualTo(HttpStatusCode.Created));

        var list = await _client.SendAsync(PrerequisiteTestHost.Request(HttpMethod.Get, Teacher, PrerequisiteTestHost.PrerequisitesPath(DevelopmentAssignmentData.CourseOib)));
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
        var request = PrerequisiteTestHost.AddPrerequisite(Teacher, DevelopmentAssignmentData.CourseOib, assignment, DevelopmentAssignmentData.OibAssignmentId,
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
        await _client.SendAsync(PrerequisiteTestHost.AddPrerequisite(Teacher, DevelopmentAssignmentData.CourseOib, assignment, DevelopmentAssignmentData.OibAssignmentId));

        var remove = await _client.SendAsync(PrerequisiteTestHost.RemovePrerequisite(Teacher, DevelopmentAssignmentData.CourseOib,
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

        var add = await _client.SendAsync(PrerequisiteTestHost.AddPrerequisite(Student, DevelopmentAssignmentData.CourseOib,
            assignment, DevelopmentAssignmentData.OibAssignmentId));
        var list = await _client.SendAsync(PrerequisiteTestHost.Request(HttpMethod.Get, Student, PrerequisiteTestHost.PrerequisitesPath(DevelopmentAssignmentData.CourseOib)));

        Assert.That(add.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(list.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(await _store.GetForAssignmentAsync(assignment), Is.Empty);
    }

    // Nastavnik koji ne predaje kurs dobija isto odbijanje kao student.
    [Test]
    public async Task TeacherOfAnotherCourse_IsDenied_AndNothingIsStored()
    {
        var assignment = await NewAssignmentAsync(DevelopmentAssignmentData.CourseOther);

        var add = await _client.SendAsync(PrerequisiteTestHost.AddPrerequisite(Teacher, DevelopmentAssignmentData.CourseOther,
            assignment, DevelopmentAssignmentData.OtherCourseAssignmentId));
        var remove = await _client.SendAsync(PrerequisiteTestHost.RemovePrerequisite(Teacher, DevelopmentAssignmentData.CourseOther,
            assignment, DevelopmentAssignmentData.OtherCourseAssignmentId));

        Assert.That(add.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(remove.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(await _store.GetForAssignmentAsync(assignment), Is.Empty);
    }

    [Test]
    public async Task WithoutSession_Returns401_AndNothingIsStored()
    {
        var assignment = await NewAssignmentAsync(DevelopmentAssignmentData.CourseOib);

        var add = await _client.SendAsync(PrerequisiteTestHost.AddPrerequisite(null, DevelopmentAssignmentData.CourseOib,
            assignment, DevelopmentAssignmentData.OibAssignmentId));

        Assert.That(add.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(await _store.GetForAssignmentAsync(assignment), Is.Empty);
    }

    // Preduslov mora biti sa istog kursa; i dodela sa kursa koji nastavnik predaje, ali iz drugog kursa, se odbija.
    [Test]
    public async Task PrerequisiteFromAnotherCourse_IsRejected()
    {
        var assignment = await NewAssignmentAsync(DevelopmentAssignmentData.CourseOib);

        var response = await _client.SendAsync(PrerequisiteTestHost.AddPrerequisite(Teacher, DevelopmentAssignmentData.CourseOib,
            assignment, DevelopmentAssignmentData.SecurityAssignmentId));

        await AssertErrorAsync(response, HttpStatusCode.BadRequest, "assignment_not_in_course");
        Assert.That(await _store.GetForAssignmentAsync(assignment), Is.Empty);
    }

    [Test]
    public async Task AssignmentCannotDependOnItself()
    {
        var assignment = await NewAssignmentAsync(DevelopmentAssignmentData.CourseOib);

        var response = await _client.SendAsync(PrerequisiteTestHost.AddPrerequisite(Teacher, DevelopmentAssignmentData.CourseOib, assignment, assignment));

        await AssertErrorAsync(response, HttpStatusCode.BadRequest, "invalid_input");
        Assert.That(await _store.GetForAssignmentAsync(assignment), Is.Empty);
    }

    // Razvojni podaci već imaju vezu "zaključana zahteva OIB vežbu 1"; obrnuta veza bi napravila ciklus.
    [Test]
    public async Task Cycle_IsRejected()
    {
        var response = await _client.SendAsync(PrerequisiteTestHost.AddPrerequisite(Teacher, DevelopmentAssignmentData.CourseOib,
            DevelopmentAssignmentData.OibAssignmentId, DevelopmentLockData.LockedAssignmentId));

        await AssertErrorAsync(response, HttpStatusCode.Conflict, "prerequisite_cycle");
        Assert.That(await _store.GetForAssignmentAsync(DevelopmentAssignmentData.OibAssignmentId), Is.Empty);
    }

    [Test]
    public async Task Duplicate_IsRejected()
    {
        var assignment = await NewAssignmentAsync(DevelopmentAssignmentData.CourseOib);
        await _client.SendAsync(PrerequisiteTestHost.AddPrerequisite(Teacher, DevelopmentAssignmentData.CourseOib, assignment, DevelopmentAssignmentData.OibAssignmentId));

        var response = await _client.SendAsync(PrerequisiteTestHost.AddPrerequisite(Teacher, DevelopmentAssignmentData.CourseOib,
            assignment, DevelopmentAssignmentData.OibAssignmentId));

        await AssertErrorAsync(response, HttpStatusCode.Conflict, "prerequisite_duplicate");
        Assert.That(await _store.GetForAssignmentAsync(assignment), Has.Count.EqualTo(1));
    }

    [TestCase("{}")]
    [TestCase("{\"assignmentId\":\"a0000000-0000-0000-0000-000000000001\"}")]
    [TestCase("{\"assignmentId\":\"a0000000-0000-0000-0000-000000000004\",\"requiredAssignmentId\":\"a0000000-0000-0000-0000-000000000001\",\"completionRequirement\":\"any\"}")]
    public async Task InvalidBody_IsRejected(string body)
    {
        var request = PrerequisiteTestHost.Request(HttpMethod.Post, Teacher, PrerequisiteTestHost.PrerequisitesPath(DevelopmentAssignmentData.CourseOib));
        request.Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");

        var response = await _client.SendAsync(request);

        await AssertErrorAsync(response, HttpStatusCode.BadRequest, "invalid_input");
    }

    // Veza drugog kursa se ne može obrisati kroz rutu kursa koji nastavnik predaje.
    [Test]
    public async Task Remove_LinkOfAnotherCourse_ReturnsNotFound_AndLinkStays()
    {
        var response = await _client.SendAsync(PrerequisiteTestHost.RemovePrerequisite(Teacher, DevelopmentAssignmentData.CourseSecurity,
            DevelopmentLockData.LockedAssignmentId, DevelopmentAssignmentData.OibAssignmentId));

        await AssertErrorAsync(response, HttpStatusCode.NotFound, "not_found");
        Assert.That(await _store.GetForAssignmentAsync(DevelopmentLockData.LockedAssignmentId), Is.Not.Empty);
    }

    [Test]
    public async Task Add_WithoutCsrfToken_IsRejected_AndNothingIsStored()
    {
        var assignment = await NewAssignmentAsync(DevelopmentAssignmentData.CourseOib);
        var request = PrerequisiteTestHost.AddPrerequisite(Teacher, DevelopmentAssignmentData.CourseOib, assignment, DevelopmentAssignmentData.OibAssignmentId);
        request.Headers.Remove("X-CSRF-TOKEN");

        var response = await _client.SendAsync(request);

        Assert.That((int)response.StatusCode, Is.InRange(400, 403));
        Assert.That(await _store.GetForAssignmentAsync(assignment), Is.Empty);
    }

    // Van Developmenta skladište nije povezano: kontrolisan 503 bez podataka, i za pravog nastavnika.
    [Test]
    public async Task OutsideDevelopment_Teacher_Gets503WithoutData()
    {
        using var factory = new PrerequisiteTestHost("Production", teacherOfEveryCourse: true);
        using var client = factory.CreateClient();

        var list = await client.SendAsync(PrerequisiteTestHost.Request(HttpMethod.Get, Teacher, PrerequisiteTestHost.PrerequisitesPath(DevelopmentAssignmentData.CourseOib)));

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
        var response = await _client.SendAsync(PrerequisiteTestHost.Request(HttpMethod.Get, Student, "/api/me/assignments"));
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
}
