using Platform.AssignmentOverview.Prerequisites;
using Platform.AssignmentOverview.Tests.Support;
using Platform.AssignmentPrerequisites.Contracts;
using Platform.AssignmentPrerequisites.Domain;
using Platform.AssignmentPrerequisites.Infrastructure;
using Platform.Assignments.Application;
using Platform.Assignments.Domain.Enums;
using Platform.Assignments.Infrastructure;
using Platform.Assignments.Domain.Models;
 
namespace Platform.AssignmentOverview.Tests.StartCheck;
 
// ASN-07 TIM 16
// Prvi zaokruzen tok: pokretanje pokusaja prolazi kroz proveru preduslova na serveru.
[TestFixture]
public sealed class GuardedStartAttemptServiceTests
{
    private const string Ana = "ana";
 
    private Assignment _first = null!;
    private Assignment _locked = null!;
    private InMemoryAssignmentPrerequisiteStore _store = null!;
    private InMemoryAttemptOutcomeReader _outcomes = null!;
    private FakeAssignmentRepository _assignments = null!;
    private StartCheckAttemptStore _attempts = null!;
    private GuardedStartAttemptService _service = null!;
 
    [SetUp]
    public async Task SetUp()
    {
        _first = NewAssignment();
        _locked = NewAssignment();
 
        _store = new InMemoryAssignmentPrerequisiteStore();
        await _store.AddAsync(AssignmentPrerequisite.Create(
            "oib", _locked.Id, _first.Id, CompletionRequirement.Passed, "teacher", DateTimeOffset.UtcNow).Value!);
 
        _outcomes = new InMemoryAttemptOutcomeReader();
        _assignments = new FakeAssignmentRepository();
        _assignments.Add(_first);
        _assignments.Add(_locked);
        _attempts = new StartCheckAttemptStore();
 
        _service = Build(new StartCheckAuthorization(true));
    }
 
    // Negativan: preduslov nije uradjen, pokusaj se NE pravi.
    [Test]
    public async Task Start_WhenPrerequisiteMissing_ReturnsNotMet_AndCreatesNoAttempt()
    {
        var result = await _service.StartAttemptAsync(_locked.Id, Ana, Guid.NewGuid());

        Assert.That(result.IsStarted, Is.False);
        Assert.That(result.ReasonCode, Is.EqualTo(PrerequisiteReasonCodes.NotMet));
        Assert.That(result.MissingAssignmentIds, Is.EqualTo(new[] { _first.Id }));
        Assert.That(_attempts.StartCalls, Is.EqualTo(0));
    }
 
    // Pozitivan: kad je preduslov uspesno uradjen, pokusaj se pokrece.
    [Test]
    public async Task Start_WhenPrerequisitePassed_CreatesAttempt()
    {
        _outcomes.AddPassed(Ana, _first.Id);
 
        var result = await _service.StartAttemptAsync(_locked.Id, Ana, Guid.NewGuid());

        Assert.That(result.IsStarted, Is.True);
        Assert.That(result.AttemptId, Is.Not.Null);
        Assert.That(_attempts.StartCalls, Is.EqualTo(1));
    }
 
    // Negativan: student bez prava ne sme da sazna da je zadatak zakljucan.
    [Test]
    public async Task Start_WhenNotAuthorized_ReturnsAccessDenied_NotPrerequisiteError()
    {
        var service = Build(new StartCheckAuthorization(false));
 
        var result = await service.StartAttemptAsync(_locked.Id, Ana, Guid.NewGuid());

        Assert.That(result.IsStarted, Is.False);
        Assert.That(result.ReasonCode, Is.EqualTo(PrerequisiteReasonCodes.AccessDenied));
        Assert.That(result.MissingAssignmentIds, Is.Empty);
        Assert.That(_attempts.StartCalls, Is.EqualTo(0));
    }
 
    // Negativan: nepostojeca dodela. P1b: isti access_denied kao dodela bez prava, da se ne otkrije postojanje.
    [Test]
    public async Task Start_WhenAssignmentNotFound_ReturnsAccessDenied()
    {
        var result = await _service.StartAttemptAsync(Guid.NewGuid(), Ana, Guid.NewGuid());

        Assert.That(result.IsStarted, Is.False);
        Assert.That(result.ReasonCode, Is.EqualTo(PrerequisiteReasonCodes.AccessDenied));
        Assert.That(result.MissingAssignmentIds, Is.Empty);
        Assert.That(_attempts.StartCalls, Is.EqualTo(0));
    }
 
    // Negativan: prazan ili nevalidan student ne prolazi, pokusaj se NE pravi.
    [TestCase("")]
    [TestCase("   ")]
    public async Task Start_WhenStudentIdIsEmpty_ReturnsAccessDenied_AndCreatesNoAttempt(string studentId)
    {
        var result = await _service.StartAttemptAsync(_locked.Id, studentId, Guid.NewGuid());

        Assert.That(result.IsStarted, Is.False);
        Assert.That(result.ReasonCode, Is.EqualTo(PrerequisiteReasonCodes.AccessDenied));
        Assert.That(_attempts.StartCalls, Is.EqualTo(0));
    }

    // Negativan: ID nije prazan, ali ima nedozvoljene znakove. Gate ga odbija (invalid_student), pokusaj se NE pravi.
    [TestCase("ana marko")]
    [TestCase("ana;drop")]
    public async Task Start_WhenStudentIdHasInvalidCharacters_ReturnsInvalidStudent_AndCreatesNoAttempt(string studentId)
    {
        var result = await _service.StartAttemptAsync(_locked.Id, studentId, Guid.NewGuid());

        Assert.That(result.IsStarted, Is.False);
        Assert.That(result.ReasonCode, Is.EqualTo(PrerequisiteReasonCodes.InvalidStudent));
        Assert.That(result.MissingAssignmentIds, Is.Empty);
        Assert.That(_attempts.StartCalls, Is.EqualTo(0));
    }

    // Negativan: preduslov je uradio DRUGI student, to ne otkljucava vezbu Ani.
    [Test]
    public async Task Start_WhenOtherStudentCompletedPrerequisite_StillLocked()
    {
        _outcomes.AddPassed("bojan", _first.Id);

        var result = await _service.StartAttemptAsync(_locked.Id, Ana, Guid.NewGuid());

        Assert.That(result.ReasonCode, Is.EqualTo(PrerequisiteReasonCodes.NotMet));
        Assert.That(_attempts.StartCalls, Is.EqualTo(0));
    }

    // Negativan: neuspesan ishod preduslova ne otkljucava vezbu.
    [Test]
    public async Task Start_WhenPrerequisiteOutcomeIsFailed_StillLocked()
    {
        _outcomes.Add(new AttemptOutcomeSnapshot(
            Guid.NewGuid(),
            _first.Id,
            Ana,
            AttemptState.Completed,
            EvaluationStatus.Completed,
            EvaluationOutcome.Failed));

        var result = await _service.StartAttemptAsync(_locked.Id, Ana, Guid.NewGuid());

        Assert.That(result.ReasonCode, Is.EqualTo(PrerequisiteReasonCodes.NotMet));
        Assert.That(_attempts.StartCalls, Is.EqualTo(0));
    }

    // Negativan: preduslov je ispunjen, ali dodela jos nije dostupna.
    // Nasa provera ne sme da zaobidje proveru roka u StartAttemptService.
    [Test]
    public async Task Start_WhenPrerequisiteMetButAssignmentNotYetAvailable_InnerServiceStillDenies()
    {
        var notYetAvailable = new Assignment(
            Guid.NewGuid(),
            "oib",
            "revision-" + Guid.NewGuid().ToString("N"),
            DateTimeOffset.UtcNow.AddDays(1),
            DateTimeOffset.UtcNow.AddDays(7),
            3,
            AssignmentScope.Course);
        _assignments.Add(notYetAvailable);
        await _store.AddAsync(AssignmentPrerequisite.Create(
            "oib", notYetAvailable.Id, _first.Id, CompletionRequirement.Passed, "teacher", DateTimeOffset.UtcNow).Value!);
        _outcomes.AddPassed(Ana, _first.Id);

        Assert.ThrowsAsync<InvalidOperationException>(
            async () => await _service.StartAttemptAsync(notYetAvailable.Id, Ana, Guid.NewGuid()));

        Assert.That(_attempts.StartCalls, Is.EqualTo(0));
    }

    // Negativan: kod razloga je opsta oznaka i ne sadrzi ID studenta ni ID zadatka.
    [Test]
    public async Task Start_WhenLocked_ReasonCodeHasNoStudentOrAssignmentIds()
    {
        var result = await _service.StartAttemptAsync(_locked.Id, Ana, Guid.NewGuid());

        Assert.That(result.ReasonCode, Is.EqualTo("prerequisite_not_met"));
        Assert.That(result.ReasonCode, Does.Not.Contain(Ana));
        Assert.That(result.ReasonCode, Does.Not.Contain(_first.Id.ToString()));
        Assert.That(result.ReasonCode, Does.Not.Contain(_locked.Id.ToString()));
    }

    private GuardedStartAttemptService Build(StartCheckAuthorization authorization)
    {
        var gate = new AssignmentPrerequisiteGate(_store, _outcomes);
        var groups = new InMemoryGroupMembership();
        var inner = new StartAttemptService(_assignments, _attempts, authorization, groups);

        // P1: novi konstruktor trazi proveru vidljivosti (ASN-05). Ana je studentkinja kursa "oib",
        // a sve dodele u ovim testovima su za ceo kurs, pa se ponasanje ovih testova ne menja.
        var enrollment = new FakeEnrollmentCheck();
        enrollment.Enroll(Ana, "oib");
        var visibility = new AssignmentLookupService(
            _assignments,
            enrollment,
            groups,
            new LoggingAssignmentVisibilityLog(
                Microsoft.Extensions.Logging.Abstractions.NullLogger<LoggingAssignmentVisibilityLog>.Instance));

        // P2: u odgovor idu samo ID-jevi iz Anine ASN-02 liste. Sve dodele ovde su za ceo kurs, pa ih Ana vidi.
        var courses = new FakeStudentCourseReader();
        courses.Enroll(Ana, "oib");
        var studentAssignments = new Platform.AssignmentOverview.Application.MyAssignmentsService(courses, _assignments);

        return new GuardedStartAttemptService(_assignments, authorization, visibility, studentAssignments, gate, inner);
    }
 
    private static Assignment NewAssignment()
        => new(
            Guid.NewGuid(),
            "oib",
            "revision-" + Guid.NewGuid().ToString("N"),
            DateTimeOffset.UtcNow.AddDays(-1),
            DateTimeOffset.UtcNow.AddDays(7),
            3,
            AssignmentScope.Course);
}