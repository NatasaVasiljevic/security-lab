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
    public void Start_WhenPrerequisiteMissing_Throws_AndCreatesNoAttempt()
    {
        var exception = Assert.ThrowsAsync<PrerequisitesNotMetException>(
            async () => await _service.StartAttemptAsync(_locked.Id, Ana, Guid.NewGuid()));
 
        Assert.That(exception!.ReasonCode, Is.EqualTo(PrerequisiteReasonCodes.NotMet));
        Assert.That(exception.MissingAssignmentIds, Is.EqualTo(new[] { _first.Id }));
        Assert.That(_attempts.StartCalls, Is.EqualTo(0));
    }
 
    // Pozitivan: kad je preduslov uspesno uradjen, pokusaj se pokrece.
    [Test]
    public async Task Start_WhenPrerequisitePassed_CreatesAttempt()
    {
        _outcomes.AddPassed(Ana, _first.Id);
 
        var attemptId = await _service.StartAttemptAsync(_locked.Id, Ana, Guid.NewGuid());
 
        Assert.That(attemptId, Is.Not.EqualTo(Guid.Empty));
        Assert.That(_attempts.StartCalls, Is.EqualTo(1));
    }
 
    // Negativan: student bez prava ne sme da sazna da je zadatak zakljucan.
    [Test]
    public void Start_WhenNotAuthorized_ThrowsAccessDenied_NotPrerequisiteError()
    {
        var service = Build(new StartCheckAuthorization(false));
 
        Assert.ThrowsAsync<UnauthorizedAccessException>(
            async () => await service.StartAttemptAsync(_locked.Id, Ana, Guid.NewGuid()));
 
        Assert.That(_attempts.StartCalls, Is.EqualTo(0));
    }
 
    // Negativan: nepostojeca dodela.
    [Test]
    public void Start_WhenAssignmentNotFound_Throws()
    {
        Assert.ThrowsAsync<KeyNotFoundException>(
            async () => await _service.StartAttemptAsync(Guid.NewGuid(), Ana, Guid.NewGuid()));
    }
 
    // Negativan: prazan ili nevalidan student ne prolazi, pokusaj se NE pravi.
    [TestCase("")]
    [TestCase("   ")]
    public void Start_WhenStudentIdIsEmpty_ThrowsAccessDenied_AndCreatesNoAttempt(string studentId)
    {
        Assert.ThrowsAsync<UnauthorizedAccessException>(
            async () => await _service.StartAttemptAsync(_locked.Id, studentId, Guid.NewGuid()));

        Assert.That(_attempts.StartCalls, Is.EqualTo(0));
    }

    // Negativan: preduslov je uradio DRUGI student, to ne otkljucava vezbu Ani.
    [Test]
    public void Start_WhenOtherStudentCompletedPrerequisite_StillLocked()
    {
        _outcomes.AddPassed("bojan", _first.Id);

        Assert.ThrowsAsync<PrerequisitesNotMetException>(
            async () => await _service.StartAttemptAsync(_locked.Id, Ana, Guid.NewGuid()));

        Assert.That(_attempts.StartCalls, Is.EqualTo(0));
    }

    // Negativan: neuspesan ishod preduslova ne otkljucava vezbu.
    [Test]
    public void Start_WhenPrerequisiteOutcomeIsFailed_StillLocked()
    {
        _outcomes.Add(new AttemptOutcomeSnapshot(
            Guid.NewGuid(),
            _first.Id,
            Ana,
            AttemptState.Completed,
            EvaluationStatus.Completed,
            EvaluationOutcome.Failed));

        Assert.ThrowsAsync<PrerequisitesNotMetException>(
            async () => await _service.StartAttemptAsync(_locked.Id, Ana, Guid.NewGuid()));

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

    // Negativan: poruka greske je opsta i ne sadrzi ID studenta ni ID zadatka.
    [Test]
    public void Start_WhenLocked_ExceptionMessageHasNoStudentOrAssignmentIds()
    {
        var exception = Assert.ThrowsAsync<PrerequisitesNotMetException>(
            async () => await _service.StartAttemptAsync(_locked.Id, Ana, Guid.NewGuid()));

        Assert.That(exception!.Message, Is.EqualTo("Prerequisites are not met."));
        Assert.That(exception.Message, Does.Not.Contain(Ana));
        Assert.That(exception.Message, Does.Not.Contain(_first.Id.ToString()));
        Assert.That(exception.Message, Does.Not.Contain(_locked.Id.ToString()));
    }

    private GuardedStartAttemptService Build(StartCheckAuthorization authorization)
    {
        var gate = new AssignmentPrerequisiteGate(_store, _outcomes);
        var inner = new StartAttemptService(_assignments, _attempts, authorization, new InMemoryGroupMembership());
 
        return new GuardedStartAttemptService(_assignments, authorization, gate, inner);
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