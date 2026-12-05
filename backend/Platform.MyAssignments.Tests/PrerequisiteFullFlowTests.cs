using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Platform.Api.Modules.Assignments.Commands;
using Platform.AssignmentOverview.Infrastructure;
using Platform.AssignmentOverview.Prerequisites;
using Platform.AssignmentPrerequisites.Contracts;
using Platform.Assignments.Contracts;
using Platform.Assignments.Domain.Enums;
using Platform.Assignments.Domain.Models;

namespace Platform.MyAssignments.Tests;

// ASN-07 (ceo tok kroz HTTP): nastavnik postavi preduslov, student vidi zaključanu dodelu i ne može da je
// pokrene, uradi prethodnu i dodela se otključa. Zamenjen je samo izvor ishoda pokušaja (ATT/EVAL ne postoji):
// test upisuje ishod za pokušaj koji je student stvarno pokrenuo kroz API, kao što bi to uradila evaluacija.
[TestFixture]
public sealed class PrerequisiteFullFlowTests
{
    private const string Teacher = PrerequisiteTestHost.Teacher;
    private const string Student = PrerequisiteTestHost.Student;
    private const string Course = DevelopmentAssignmentData.CourseOib;

    private static readonly DateTimeOffset Due = new(2030, 1, 31, 22, 59, 0, TimeSpan.Zero);

    private PrerequisiteTestHost _factory = null!;
    private HttpClient _client = null!;
    private IAssignmentRepository _assignments = null!;
    private InMemoryAttemptOutcomeReader _outcomes = null!;
    private DevelopmentAttemptStore _attempts = null!;

    [OneTimeSetUp]
    public void SetUp()
    {
        _factory = new PrerequisiteTestHost("Development", configure: services =>
        {
            services.RemoveAll<IAttemptOutcomeReader>();
            services.AddSingleton<InMemoryAttemptOutcomeReader>();
            services.AddSingleton<IAttemptOutcomeReader>(sp => sp.GetRequiredService<InMemoryAttemptOutcomeReader>());
        });
        _client = _factory.CreateClient();
        _assignments = _factory.Services.GetRequiredService<IAssignmentRepository>();
        _outcomes = _factory.Services.GetRequiredService<InMemoryAttemptOutcomeReader>();
        _attempts = _factory.Services.GetRequiredService<DevelopmentAttemptStore>();
    }

    [OneTimeTearDown]
    public void TearDown()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    [Test]
    public async Task TeacherSetsPrerequisite_StudentIsLocked_CompletesRequired_AndAssignmentUnlocks()
    {
        var (required, dependent) = await NewPairAsync();

        // 1. Nastavnik postavlja preduslov.
        var add = await _client.SendAsync(PrerequisiteTestHost.AddPrerequisite(Teacher, Course, dependent, required));
        Assert.That(add.StatusCode, Is.EqualTo(HttpStatusCode.Created));

        // 2. Student vidi zaključanu dodelu i koja dodela mu fali.
        var locked = await StudentItemAsync(dependent);
        Assert.That(locked.GetProperty("isLocked").GetBoolean(), Is.True);
        Assert.That(locked.GetProperty("availability").GetString(), Is.EqualTo("locked"));
        Assert.That(MissingIds(locked), Is.EqualTo(new[] { required }));

        // 3. Direktan API poziv mimo stranice se odbija na serveru i ne pravi pokušaj.
        var blocked = await _client.SendAsync(PrerequisiteTestHost.StartAttempt(Student, dependent));
        await AssertStartCodeAsync(blocked, HttpStatusCode.Conflict, "prerequisite_not_met");
        Assert.That(_attempts.CountFor(dependent, Student), Is.EqualTo(0));

        // 4. Student radi prethodnu dodelu i evaluacija je oceni kao uspešnu.
        var attemptId = await StartAsync(required);
        RecordOutcome(attemptId, required, Student, EvaluationOutcome.Passed);

        // 5. Dodela je otključana u listi i pokretanje prolazi.
        var unlocked = await StudentItemAsync(dependent);
        Assert.That(unlocked.GetProperty("isLocked").GetBoolean(), Is.False);
        Assert.That(unlocked.GetProperty("availability").GetString(), Is.EqualTo("available"));
        Assert.That(MissingIds(unlocked), Is.Empty);

        var started = await _client.SendAsync(PrerequisiteTestHost.StartAttempt(Student, dependent));
        Assert.That(started.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        Assert.That(_attempts.CountFor(dependent, Student), Is.EqualTo(1));
    }

    // Pokušaj koji nije uspešno ocenjen ne otključava: neuspeh, predat a neocenjen, tehnička greška.
    [TestCase(AttemptState.Completed, EvaluationStatus.Completed, EvaluationOutcome.Failed)]
    [TestCase(AttemptState.Submitted, null, null)]
    [TestCase(AttemptState.Completed, EvaluationStatus.TechnicalError, null)]
    public async Task RequiredNotPassed_AssignmentStaysLocked_AndStartIsRejected(
        AttemptState state,
        EvaluationStatus? evaluation,
        EvaluationOutcome? outcome)
    {
        var (required, dependent) = await LinkedPairAsync();
        var attemptId = await StartAsync(required);
        _outcomes.Add(new AttemptOutcomeSnapshot(attemptId, required, Student, state, evaluation, outcome));

        Assert.That((await StudentItemAsync(dependent)).GetProperty("isLocked").GetBoolean(), Is.True);
        var start = await _client.SendAsync(PrerequisiteTestHost.StartAttempt(Student, dependent));
        await AssertStartCodeAsync(start, HttpStatusCode.Conflict, "prerequisite_not_met");
        Assert.That(_attempts.CountFor(dependent, Student), Is.EqualTo(0));
    }

    // Uspešan pokušaj drugog studenta ne otključava dodelu ovom studentu.
    [Test]
    public async Task OtherStudentPassedRequired_AssignmentStaysLocked()
    {
        var (required, dependent) = await LinkedPairAsync();
        RecordOutcome(Guid.NewGuid(), required, Guid.NewGuid().ToString("D"), EvaluationOutcome.Passed);

        Assert.That((await StudentItemAsync(dependent)).GetProperty("isLocked").GetBoolean(), Is.True);
        var start = await _client.SendAsync(PrerequisiteTestHost.StartAttempt(Student, dependent));
        await AssertStartCodeAsync(start, HttpStatusCode.Conflict, "prerequisite_not_met");
    }

    // Kasniji neuspeh ne poništava raniji uspeh (pravilo „urađeno“).
    [Test]
    public async Task LaterFailedAttempt_DoesNotRelockAssignment()
    {
        var (required, dependent) = await LinkedPairAsync();
        RecordOutcome(await StartAsync(required), required, Student, EvaluationOutcome.Passed);
        RecordOutcome(await StartAsync(required), required, Student, EvaluationOutcome.Failed);

        Assert.That((await StudentItemAsync(dependent)).GetProperty("isLocked").GetBoolean(), Is.False);
    }

    // Nastavnik ukloni preduslov: dodela se otključava bez urađene prethodne.
    [Test]
    public async Task TeacherRemovesPrerequisite_AssignmentUnlocks_AndStartSucceeds()
    {
        var (required, dependent) = await LinkedPairAsync();

        var remove = await _client.SendAsync(PrerequisiteTestHost.RemovePrerequisite(Teacher, Course, dependent, required));
        Assert.That(remove.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));

        Assert.That((await StudentItemAsync(dependent)).GetProperty("isLocked").GetBoolean(), Is.False);
        var start = await _client.SendAsync(PrerequisiteTestHost.StartAttempt(Student, dependent));
        Assert.That(start.StatusCode, Is.EqualTo(HttpStatusCode.Created));
    }

    // Student ne može sam sebi da ukloni preduslov; dodela ostaje zaključana.
    [Test]
    public async Task StudentCannotRemovePrerequisite_AssignmentStaysLocked()
    {
        var (required, dependent) = await LinkedPairAsync();

        var remove = await _client.SendAsync(PrerequisiteTestHost.RemovePrerequisite(Student, Course, dependent, required));
        Assert.That(remove.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));

        Assert.That((await StudentItemAsync(dependent)).GetProperty("isLocked").GetBoolean(), Is.True);
    }

    private async Task<(Guid Required, Guid Dependent)> LinkedPairAsync()
    {
        var pair = await NewPairAsync();
        var add = await _client.SendAsync(PrerequisiteTestHost.AddPrerequisite(Teacher, Course, pair.Dependent, pair.Required));
        Assert.That(add.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        return pair;
    }

    private async Task<(Guid Required, Guid Dependent)> NewPairAsync()
    {
        var required = new Assignment(Guid.NewGuid(), Course, "rev-required", null, Due, 3, AssignmentScope.Course);
        var dependent = new Assignment(Guid.NewGuid(), Course, "rev-dependent", null, Due, 3, AssignmentScope.Course);
        await _assignments.AddAsync(required);
        await _assignments.AddAsync(dependent);
        return (required.Id, dependent.Id);
    }

    private async Task<Guid> StartAsync(Guid assignmentId)
    {
        var response = await _client.SendAsync(PrerequisiteTestHost.StartAttempt(Student, assignmentId));
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("attemptId").GetGuid();
    }

    private void RecordOutcome(Guid attemptId, Guid assignmentId, string studentId, EvaluationOutcome outcome) =>
        _outcomes.Add(new AttemptOutcomeSnapshot(
            attemptId, assignmentId, studentId, AttemptState.Completed, EvaluationStatus.Completed, outcome));

    private async Task<JsonElement> StudentItemAsync(Guid assignmentId)
    {
        var response = await _client.SendAsync(
            PrerequisiteTestHost.Request(HttpMethod.Get, Student, "/api/me/assignments"));
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("assignments").EnumerateArray()
            .Single(a => a.GetProperty("assignmentId").GetGuid() == assignmentId)
            .Clone();
    }

    private static Guid[] MissingIds(JsonElement item) =>
        item.GetProperty("missingAssignmentIds").EnumerateArray().Select(x => x.GetGuid()).ToArray();

    private static async Task AssertStartCodeAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.That(response.StatusCode, Is.EqualTo(status));
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.That(json.RootElement.GetProperty("code").GetString(), Is.EqualTo(code));
    }
}
