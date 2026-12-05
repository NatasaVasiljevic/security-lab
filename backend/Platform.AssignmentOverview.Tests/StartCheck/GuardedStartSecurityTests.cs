using Microsoft.Extensions.Logging.Abstractions;
using Platform.AssignmentOverview.Prerequisites;
using Platform.AssignmentOverview.Tests.Support;
using Platform.AssignmentPrerequisites.Contracts;
using Platform.AssignmentPrerequisites.Domain;
using Platform.AssignmentPrerequisites.Infrastructure;
using Platform.Assignments.Application;
using Platform.Assignments.Contracts;
using Platform.Assignments.Domain.Enums;
using Platform.Assignments.Domain.Models;
using Platform.Assignments.Infrastructure;

namespace Platform.AssignmentOverview.Tests.StartCheck;

// ASN-07 TIM 16 (Dimitrije Pešić): bezbednosni testovi za pokretanje pokušaja, nalaz P1.
// Pravilo: vidljivost dodele (upis i grupa, ASN-05) proverava se PRE preduslova.
// Student koji ne vidi dodelu ne sme da sazna ništa o njenim preduslovima,
// a skladište preduslova, čitač ishoda i StartAttemptService tima 15 se tada uopšte ne pozivaju.
// Skrivena dodela daje isti odgovor kao nepostojeća (isto pravilo kao AssignmentLookupService
// i GET /api/assignments/{id}, gde je odgovor 404 not_found za oba slučaja).
[TestFixture]
public sealed class GuardedStartSecurityTests
{
    private const string Ana = "ana";
    private const string Marko = "marko";
    private const string Course = "oib";
    private const string GroupG1 = "g1";

    private Assignment _prerequisite = null!;   // dodela za ceo kurs, mora prva
    private Assignment _groupLocked = null!;    // dodela samo za grupu g1, zahteva _prerequisite
    private Assignment _groupOpen = null!;      // dodela samo za grupu g1, bez preduslova

    private FakeAssignmentRepository _assignments = null!;
    private FakeEnrollmentCheck _enrollment = null!;
    private InMemoryGroupMembership _groups = null!;
    private SpyPrerequisiteStore _store = null!;
    private SpyOutcomeReader _outcomes = null!;
    private CountingStartAuthorization _innerAuthorization = null!;
    private StartCheckAttemptStore _attempts = null!;

    [SetUp]
    public async Task SetUp()
    {
        _prerequisite = NewAssignment(AssignmentScope.Course, groupId: null);
        _groupLocked = NewAssignment(AssignmentScope.Group, GroupG1);
        _groupOpen = NewAssignment(AssignmentScope.Group, GroupG1);

        _assignments = new FakeAssignmentRepository();
        _assignments.Add(_prerequisite, _groupLocked, _groupOpen);

        // Ana i Marko su studenti kursa; samo Marko je u grupi g1.
        _enrollment = new FakeEnrollmentCheck();
        _enrollment.Enroll(Ana, Course);
        _enrollment.Enroll(Marko, Course);

        _groups = new InMemoryGroupMembership();
        Assert.That(_groups.Add(Course, GroupG1, Marko).IsSuccess, Is.True);

        _store = new SpyPrerequisiteStore();
        await _store.AddAsync(AssignmentPrerequisite.Create(
            Course, _groupLocked.Id, _prerequisite.Id, CompletionRequirement.Passed, "teacher", DateTimeOffset.UtcNow).Value!);
        _store.ResetCounters();

        _outcomes = new SpyOutcomeReader();
        _innerAuthorization = new CountingStartAuthorization();
        _attempts = new StartCheckAttemptStore();
    }

    // P1-T01: student kursa van grupe, preduslov nije ispunjen.
    // Pre ispravke je dobijao prerequisite_not_met i ID preduslova, iako dodelu ne sme ni da vidi.
    [Test]
    public async Task Start_WhenStudentNotInAssignmentGroup_AndPrerequisiteMissing_ReturnsAccessDenied_WithoutMissingIds()
    {
        var service = Build(_groups);

        var result = await service.StartAttemptAsync(_groupLocked.Id, Ana, Guid.NewGuid());

        Assert.Multiple(() =>
        {
            Assert.That(result.IsStarted, Is.False);
            Assert.That(result.AttemptId, Is.Null);
            Assert.That(result.ReasonCode, Is.EqualTo(HiddenAssignmentCode));
            Assert.That(result.ReasonCode, Is.Not.EqualTo(PrerequisiteReasonCodes.NotMet));
            Assert.That(result.MissingAssignmentIds, Is.Empty);
            Assert.That(_attempts.StartCalls, Is.EqualTo(0));
        });
    }

    // P1-T02: za studenta van grupe preduslovi se ne čitaju, ishodi se ne traže, unutrašnji servis se ne zove.
    [Test]
    public async Task Start_WhenStudentNotInAssignmentGroup_PrerequisitesAreNeverQueried()
    {
        var service = Build(_groups);

        await service.StartAttemptAsync(_groupLocked.Id, Ana, Guid.NewGuid());

        Assert.Multiple(() =>
        {
            Assert.That(_store.ReadCalls, Is.EqualTo(0), "skladište preduslova");
            Assert.That(_outcomes.Calls, Is.EqualTo(0), "čitač ishoda pokušaja");
            Assert.That(_innerAuthorization.Calls, Is.EqualTo(0), "StartAttemptService tima 15");
            Assert.That(_attempts.StartCalls, Is.EqualTo(0), "kreiranje pokušaja");
        });
    }

    // P1-T03: grupna dodela bez preduslova. Odbijanje je rezultat, ne UnauthorizedAccessException iz unutrašnjeg servisa.
    [Test]
    public async Task Start_WhenStudentNotInAssignmentGroup_AndNoPrerequisites_ReturnsAccessDenied()
    {
        var service = Build(_groups);

        StartAttemptResult? result = null;
        Assert.DoesNotThrowAsync(async () =>
            result = await service.StartAttemptAsync(_groupOpen.Id, Ana, Guid.NewGuid()));

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.Not.Null);
            Assert.That(result!.IsStarted, Is.False);
            Assert.That(result.ReasonCode, Is.EqualTo(HiddenAssignmentCode));
            Assert.That(result.MissingAssignmentIds, Is.Empty);
            Assert.That(_attempts.StartCalls, Is.EqualTo(0));
        });
    }

    // P1-T04: provera članstva u grupi pukne (obična greška infrastrukture). Fail closed:
    // odbijanje bez preduslova, bez pokušaja i bez detalja o dodeli.
    [Test]
    public async Task Start_WhenGroupMembershipCheckThrows_ReturnsAccessDenied_AndCreatesNoAttempt()
    {
        var service = Build(new ThrowingGroupMembership(new InvalidOperationException("membership store down")));

        StartAttemptResult? result = null;
        Assert.DoesNotThrowAsync(async () =>
            result = await service.StartAttemptAsync(_groupLocked.Id, Marko, Guid.NewGuid()));

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.Not.Null);
            Assert.That(result!.IsStarted, Is.False);
            Assert.That(result.ReasonCode, Is.EqualTo(HiddenAssignmentCode));
            Assert.That(result.MissingAssignmentIds, Is.Empty);
            Assert.That(_store.ReadCalls, Is.EqualTo(0), "skladište preduslova");
            Assert.That(_outcomes.Calls, Is.EqualTo(0), "čitač ishoda pokušaja");
            Assert.That(_innerAuthorization.Calls, Is.EqualTo(0), "StartAttemptService tima 15");
            Assert.That(_attempts.StartCalls, Is.EqualTo(0));
        });
    }

    // P1-T05 (pozitivan): član grupe sa uspešno urađenim preduslovom pokreće pokušaj, tačno jednom.
    [Test]
    public async Task Start_WhenStudentInAssignmentGroup_AndPrerequisitePassed_CreatesAttempt()
    {
        _outcomes.Inner.AddPassed(Marko, _prerequisite.Id);
        var service = Build(_groups);

        var result = await service.StartAttemptAsync(_groupLocked.Id, Marko, Guid.NewGuid());

        Assert.Multiple(() =>
        {
            Assert.That(result.IsStarted, Is.True);
            Assert.That(result.AttemptId, Is.Not.Null);
            Assert.That(result.ReasonCode, Is.Null);
            Assert.That(_innerAuthorization.Calls, Is.EqualTo(1), "StartAttemptService tima 15");
            Assert.That(_attempts.StartCalls, Is.EqualTo(1));
            Assert.That(_outcomes.RequestedStudentIds, Is.EquivalentTo(new[] { Marko }));
        });
    }

    // P1-T06: dodela skrivena grupom i nepostojeća dodela daju isti odgovor,
    // pa student pogađanjem ID-ja ne sazna da tuđa grupna dodela postoji.
    [Test]
    public async Task Start_WhenAssignmentHiddenByGroup_ResultMatchesNonexistentAssignment()
    {
        var service = Build(_groups);

        var hidden = await service.StartAttemptAsync(_groupLocked.Id, Ana, Guid.NewGuid());
        var missing = await service.StartAttemptAsync(Guid.NewGuid(), Ana, Guid.NewGuid());

        Assert.Multiple(() =>
        {
            Assert.That(hidden.IsStarted, Is.EqualTo(missing.IsStarted));
            Assert.That(hidden.ReasonCode, Is.EqualTo(missing.ReasonCode));
            Assert.That(hidden.MissingAssignmentIds, Is.EqualTo(missing.MissingAssignmentIds));
            Assert.That(_attempts.StartCalls, Is.EqualTo(0));
        });
    }

    // P1-T07: otkazivanje se ne guta. Token iz poziva stiže do provere grupe,
    // OperationCanceledException izlazi napolje, a preduslovi se pre toga ne čitaju.
    [Test]
    public void Start_WhenCancelledDuringGroupCheck_PropagatesCancellation_AndCreatesNoAttempt()
    {
        var service = Build(_groups);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Assert.That(
            async () => await service.StartAttemptAsync(_groupLocked.Id, Marko, Guid.NewGuid(), cancellation.Token),
            Throws.InstanceOf<OperationCanceledException>());

        Assert.Multiple(() =>
        {
            Assert.That(_store.ReadCalls, Is.EqualTo(0), "skladište preduslova");
            Assert.That(_outcomes.Calls, Is.EqualTo(0), "čitač ishoda pokušaja");
            Assert.That(_attempts.StartCalls, Is.EqualTo(0));
        });
    }

    // Kanonski kod za dodelu koju student ne vidi: isti kao za nepostojeću (ASN-05, AssignmentLookupService).
    private const string HiddenAssignmentCode = PrerequisiteReasonCodes.AssignmentNotFound;

    private GuardedStartAttemptService Build(IGroupMembership groups)
    {
        var gate = new AssignmentPrerequisiteGate(_store, _outcomes);
        var inner = new StartAttemptService(_assignments, _attempts, _innerAuthorization, groups);

        // Vidljivost dodele: pravi servis tima 13 sa istim upisima i istom proverom grupe.
        var visibility = new AssignmentLookupService(
            _assignments,
            _enrollment,
            groups,
            new LoggingAssignmentVisibilityLog(NullLogger<LoggingAssignmentVisibilityLog>.Instance));

        // Autorizacija na nivou kursa (IStartAttemptAuthorization) prolazi; ovi testovi gađaju grupu.
        return new GuardedStartAttemptService(_assignments, new StartCheckAuthorization(true), visibility, gate, inner);
    }

    private static Assignment NewAssignment(AssignmentScope scope, string? groupId)
        => new(
            Guid.NewGuid(),
            Course,
            "revision-" + Guid.NewGuid().ToString("N"),
            DateTimeOffset.UtcNow.AddDays(-1),
            DateTimeOffset.UtcNow.AddDays(7),
            3,
            scope,
            groupId: groupId);

    // Broji pozive autorizacije unutrašnjeg StartAttemptService: tako se vidi da li je on uopšte pozvan.
    private sealed class CountingStartAuthorization : IStartAttemptAuthorization
    {
        public int Calls { get; private set; }

        public ValueTask<bool> CanStartAsync(
            string studentId,
            Guid assignmentId,
            string courseId,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            return ValueTask.FromResult(true);
        }
    }

    // Pravo memorijsko skladište preduslova, uz brojanje čitanja.
    private sealed class SpyPrerequisiteStore : IAssignmentPrerequisiteStore
    {
        private readonly InMemoryAssignmentPrerequisiteStore _inner = new();

        public int ReadCalls { get; private set; }

        public void ResetCounters() => ReadCalls = 0;

        public ValueTask<IReadOnlyList<AssignmentPrerequisite>> GetForCourseAsync(
            string courseId,
            CancellationToken cancellationToken = default)
        {
            ReadCalls++;
            return _inner.GetForCourseAsync(courseId, cancellationToken);
        }

        public ValueTask<IReadOnlyList<AssignmentPrerequisite>> GetForAssignmentAsync(
            Guid assignmentId,
            CancellationToken cancellationToken = default)
        {
            ReadCalls++;
            return _inner.GetForAssignmentAsync(assignmentId, cancellationToken);
        }

        public ValueTask<AddPrerequisiteOutcome> AddAsync(
            AssignmentPrerequisite prerequisite,
            CancellationToken cancellationToken = default)
            => _inner.AddAsync(prerequisite, cancellationToken);

        public ValueTask<bool> RemoveAsync(
            Guid assignmentId,
            Guid requiredAssignmentId,
            CancellationToken cancellationToken = default)
            => _inner.RemoveAsync(assignmentId, requiredAssignmentId, cancellationToken);
    }

    // Pravi memorijski čitač ishoda, uz brojanje poziva i pamćenje traženih studenata.
    private sealed class SpyOutcomeReader : IAttemptOutcomeReader
    {
        public InMemoryAttemptOutcomeReader Inner { get; } = new();

        public int Calls { get; private set; }

        public List<string> RequestedStudentIds { get; } = new();

        public ValueTask<IReadOnlyList<AttemptOutcomeSnapshot>> GetForStudentAsync(
            string studentId,
            IReadOnlyCollection<Guid> assignmentIds,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            RequestedStudentIds.Add(studentId);
            return Inner.GetForStudentAsync(studentId, assignmentIds, cancellationToken);
        }
    }

    // Provera grupe koja uvek pukne: glumi nedostupan modul članstava.
    private sealed class ThrowingGroupMembership : IGroupMembership
    {
        private readonly Exception _error;

        public ThrowingGroupMembership(Exception error)
        {
            _error = error;
        }

        public ValueTask<bool> IsGroupMemberAsync(
            string studentId,
            string courseId,
            string groupId,
            CancellationToken cancellationToken = default)
            => ValueTask.FromException<bool>(_error);
    }
}
