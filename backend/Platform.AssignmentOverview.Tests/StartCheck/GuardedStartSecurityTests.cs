using Microsoft.Extensions.Logging.Abstractions;
using Platform.AssignmentOverview.Application;
using Platform.AssignmentOverview.Contracts;
using Platform.AssignmentOverview.Domain;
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
// P1b: pri pokretanju je taj zajednički odgovor access_denied, isti kao za dodelu bez prava pokretanja.
[TestFixture]
public sealed class GuardedStartSecurityTests
{
    private const string Ana = "ana";
    private const string Marko = "marko";
    private const string Course = "oib";
    private const string GroupG1 = "g1";
    private const string GroupG2 = "g2";

    private Assignment _prerequisite = null!;   // dodela za ceo kurs, mora prva
    private Assignment _groupLocked = null!;    // dodela samo za grupu g1, zahteva _prerequisite
    private Assignment _groupOpen = null!;      // dodela samo za grupu g1, bez preduslova

    private FakeAssignmentRepository _assignments = null!;
    private FakeEnrollmentCheck _enrollment = null!;
    private FakeStudentCourseReader _courses = null!;
    private InMemoryGroupMembership _groups = null!;
    private SpyPrerequisiteStore _store = null!;
    private SpyOutcomeReader _outcomes = null!;
    private CountingStartAuthorization _innerAuthorization = null!;
    private CountingAttemptStore _attempts = null!;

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

        // Isti upisi za ASN-02 listu (modul članstava), da lista i provera upisa govore isto.
        _courses = new FakeStudentCourseReader();
        _courses.Enroll(Ana, Course);
        _courses.Enroll(Marko, Course);

        _groups = new InMemoryGroupMembership();
        Assert.That(_groups.Add(Course, GroupG1, Marko).IsSuccess, Is.True);

        _store = new SpyPrerequisiteStore();
        await _store.AddAsync(AssignmentPrerequisite.Create(
            Course, _groupLocked.Id, _prerequisite.Id, CompletionRequirement.Passed, "teacher", DateTimeOffset.UtcNow).Value!);
        _store.ResetCounters();

        _outcomes = new SpyOutcomeReader();
        _innerAuthorization = new CountingStartAuthorization();
        _attempts = new CountingAttemptStore();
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
            Assert.That(result.ReasonCode, Is.EqualTo(UniformDenialCode));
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
            Assert.That(result.ReasonCode, Is.EqualTo(UniformDenialCode));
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
            Assert.That(result.ReasonCode, Is.EqualTo(UniformDenialCode));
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

    // ===================================================================================
    // P1b: jedinstveno odbijanje (nalaz Kristine Pavlović).
    // Pre ispravke: nepostojeća i skrivena dodela -> assignment_not_found, dodela bez prava -> access_denied.
    // Razlika je otkrivala da dodela postoji (u kursu gde student nema prava). Sada je svako odbijanje isto.
    // ===================================================================================

    public enum DenialScenario
    {
        Nonexistent,
        HiddenByGroup,
        NotEnrolledInCourse,
        NoStartPermission
    }

    private const string CourseWeb = "web";   // autorizacija dozvoljava, ali Ana nije upisana
    private const string CourseKpz = "kpz";   // Ana je upisana, ali autorizacija ne dozvoljava pokretanje

    // Svaki slučaj, sam za sebe: access_denied, bez ID-jeva, bez pokušaja, preduslovi se ne čitaju.
    [TestCase(DenialScenario.Nonexistent)]
    [TestCase(DenialScenario.HiddenByGroup)]
    [TestCase(DenialScenario.NotEnrolledInCourse)]
    [TestCase(DenialScenario.NoStartPermission)]
    public async Task Start_WhenStudentMayNotStartAssignment_ReturnsAccessDenied_WithoutPrerequisiteEvaluation(
        DenialScenario scenario)
    {
        var (service, assignmentId, _) = await DenialSetupAsync(scenario);

        var result = await service.StartAttemptAsync(assignmentId, Ana, Guid.NewGuid());

        Assert.Multiple(() =>
        {
            Assert.That(result.IsStarted, Is.False);
            Assert.That(result.AttemptId, Is.Null);
            Assert.That(result.ReasonCode, Is.EqualTo(PrerequisiteReasonCodes.AccessDenied));
            Assert.That(result.ReasonCode, Is.Not.EqualTo(PrerequisiteReasonCodes.NotMet));
            Assert.That(result.MissingAssignmentIds, Is.Empty);
            Assert.That(_store.ReadCalls, Is.EqualTo(0), "skladište preduslova");
            Assert.That(_outcomes.Calls, Is.EqualTo(0), "čitač ishoda");
            Assert.That(_innerAuthorization.Calls, Is.EqualTo(0), "StartAttemptService tima 15");
            Assert.That(_attempts.StartCalls, Is.EqualTo(0));
        });
    }

    // Sva četiri odbijanja su za studenta nerazlučiva: isti kod, isti oblik, isti (prazan) sadržaj.
    // Tekst rezultata ne sadrži ID dodele, kurs, grupu ni ID preduslova.
    [Test]
    public async Task Start_NonexistentHiddenAndUnauthorizedAssignments_GiveIdenticalDenial()
    {
        var results = new List<(DenialScenario Scenario, StartAttemptResult Result, string[] Secrets)>();
        foreach (DenialScenario scenario in Enum.GetValues<DenialScenario>())
        {
            await SetUp();
            var (service, assignmentId, secrets) = await DenialSetupAsync(scenario);
            results.Add((scenario, await service.StartAttemptAsync(assignmentId, Ana, Guid.NewGuid()), secrets));
        }

        var reference = results[0].Result;
        Assert.Multiple(() =>
        {
            foreach (var (scenario, result, secrets) in results)
            {
                Assert.That(result.IsStarted, Is.EqualTo(reference.IsStarted), scenario.ToString());
                Assert.That(result.AttemptId, Is.EqualTo(reference.AttemptId), scenario.ToString());
                Assert.That(result.ReasonCode, Is.EqualTo(reference.ReasonCode), scenario.ToString());
                Assert.That(result.MissingAssignmentIds, Is.EqualTo(reference.MissingAssignmentIds), scenario.ToString());

                string visible = result.ToString();
                foreach (string secret in secrets)
                {
                    Assert.That(visible, Does.Not.Contain(secret), $"{scenario}: {secret}");
                }
            }

            Assert.That(reference.ReasonCode, Is.EqualTo(PrerequisiteReasonCodes.AccessDenied));
        });
    }

    // Svaka dodela ima nepoložen preduslov, pa bi prolaz do gate-a dao prerequisite_not_met i ID.
    private async Task<(GuardedStartAttemptService Service, Guid AssignmentId, string[] Secrets)> DenialSetupAsync(
        DenialScenario scenario)
    {
        _enrollment.Enroll(Ana, CourseKpz);
        _courses.Enroll(Ana, Course, CourseKpz);
        var service = Build(_groups, authorization: new CourseStartAuthorization(Course, CourseWeb));

        Assignment? target = scenario switch
        {
            DenialScenario.Nonexistent => null,
            DenialScenario.HiddenByGroup => _groupLocked,
            DenialScenario.NotEnrolledInCourse => NewAssignment(AssignmentScope.Course, groupId: null, course: CourseWeb),
            DenialScenario.NoStartPermission => NewAssignment(AssignmentScope.Course, groupId: null, course: CourseKpz),
            _ => throw new ArgumentOutOfRangeException(nameof(scenario))
        };

        if (target is null)
        {
            return (service, Guid.NewGuid(), new[] { _prerequisite.Id.ToString() });
        }

        if (target != _groupLocked)
        {
            var required = NewAssignment(AssignmentScope.Course, groupId: null, course: target.CourseId);
            _assignments.Add(target, required);
            await _store.AddAsync(AssignmentPrerequisite.Create(
                target.CourseId, target.Id, required.Id, CompletionRequirement.Passed, "teacher", DateTimeOffset.UtcNow).Value!);
            _store.ResetCounters();
            return (service, target.Id, new[] { target.Id.ToString(), target.CourseId, required.Id.ToString(), target.PublishedLabRevisionId });
        }

        return (service, target.Id, new[] { target.Id.ToString(), GroupG1, _prerequisite.Id.ToString(), target.PublishedLabRevisionId });
    }

    // ===================================================================================
    // P2: ID-jevi preduslova koje student ne vidi.
    // Pravilo: zaključanost računa CEO skup preduslova, ali studentu se pokazuju samo ID-jevi
    // dodela iz njegove ASN-02 liste (isto pravilo kao AssignmentLockService za prikaz „zaključano“).
    // U svim P2 testovima ciljna dodela je za ceo kurs, pa je Ana vidi i prolazi P1 proveru.
    // ===================================================================================

    // P2-T01: jedini preduslov je dodela grupe g2, u kojoj Ana nije. Ostaje zaključano, ID se ne otkriva.
    [Test]
    public async Task Start_WhenMissingPrerequisiteIsInOtherGroup_DoesNotRevealItsId()
    {
        var hidden = NewAssignment(AssignmentScope.Group, GroupG2);
        var target = NewAssignment(AssignmentScope.Course, groupId: null);
        _assignments.Add(hidden, target);
        await RequireAsync(target, hidden.Id);

        var result = await Build(_groups).StartAttemptAsync(target.Id, Ana, Guid.NewGuid());

        Assert.Multiple(() =>
        {
            Assert.That(result.IsStarted, Is.False);
            Assert.That(result.ReasonCode, Is.EqualTo(PrerequisiteReasonCodes.NotMet));
            Assert.That(result.MissingAssignmentIds, Does.Not.Contain(hidden.Id));
            Assert.That(result.MissingAssignmentIds, Is.Empty);
            Assert.That(_attempts.StartCalls, Is.EqualTo(0));
        });
    }

    // P2-T02: dva preduslova koja fale, jedan vidljiv i jedan skriven. Vraća se samo vidljivi.
    [Test]
    public async Task Start_WhenSomeMissingPrerequisitesAreHidden_RevealsOnlyVisibleOnes()
    {
        var hidden = NewAssignment(AssignmentScope.Group, GroupG2);
        var target = NewAssignment(AssignmentScope.Course, groupId: null);
        _assignments.Add(hidden, target);
        await RequireAsync(target, _prerequisite.Id);
        await RequireAsync(target, hidden.Id);

        var result = await Build(_groups).StartAttemptAsync(target.Id, Ana, Guid.NewGuid());

        Assert.Multiple(() =>
        {
            Assert.That(result.IsStarted, Is.False);
            Assert.That(result.ReasonCode, Is.EqualTo(PrerequisiteReasonCodes.NotMet));
            Assert.That(result.MissingAssignmentIds, Is.EqualTo(new[] { _prerequisite.Id }));
            Assert.That(result.MissingAssignmentIds, Does.Not.Contain(hidden.Id));
            Assert.That(_attempts.StartCalls, Is.EqualTo(0));
        });
    }

    // P2-T03: veza pokazuje na dodelu koje više nema. Nema ishoda, pa ostaje zaključano; ID se ne otkriva.
    [Test]
    public async Task Start_WhenPrerequisiteAssignmentNoLongerExists_DoesNotRevealId()
    {
        var gone = Guid.NewGuid();
        var target = NewAssignment(AssignmentScope.Course, groupId: null);
        _assignments.Add(target);
        await RequireAsync(target, gone);

        var result = await Build(_groups).StartAttemptAsync(target.Id, Ana, Guid.NewGuid());

        Assert.Multiple(() =>
        {
            Assert.That(result.IsStarted, Is.False);
            Assert.That(result.ReasonCode, Is.EqualTo(PrerequisiteReasonCodes.NotMet));
            Assert.That(result.MissingAssignmentIds, Does.Not.Contain(gone));
            Assert.That(result.MissingAssignmentIds, Is.Empty);
            Assert.That(_attempts.StartCalls, Is.EqualTo(0));
        });
    }

    // P2-T04: start i ASN-02 lista (AssignmentLockService) za iste podatke pokazuju iste ID-jeve,
    // i oboje smatraju dodelu zaključanom iako je jedan preduslov skriven.
    [Test]
    public async Task Start_AndLockList_ReportSameMissingIds()
    {
        var hidden = NewAssignment(AssignmentScope.Group, GroupG2);
        var target = NewAssignment(AssignmentScope.Course, groupId: null);
        _assignments.Add(hidden, target);
        await RequireAsync(target, _prerequisite.Id);
        await RequireAsync(target, hidden.Id);

        var list = await StudentList(_groups).GetForStudentAsync(Ana);
        Assert.That(list.IsSuccess, Is.True);
        var locks = await new AssignmentLockService(_store, _outcomes).GetLockStatusesAsync(Ana, list.Value!);
        var lockStatus = locks.Value![target.Id];

        var result = await Build(_groups).StartAttemptAsync(target.Id, Ana, Guid.NewGuid());

        Assert.Multiple(() =>
        {
            Assert.That(lockStatus.IsLocked, Is.True);
            Assert.That(result.IsStarted, Is.False);
            Assert.That(result.ReasonCode, Is.EqualTo(PrerequisiteReasonCodes.NotMet));
            Assert.That(result.MissingAssignmentIds, Is.EquivalentTo(lockStatus.MissingAssignmentIds));
            Assert.That(result.MissingAssignmentIds, Is.EquivalentTo(new[] { _prerequisite.Id }));
            Assert.That(_attempts.StartCalls, Is.EqualTo(0));
        });
    }

    // P2-T05 (pozitivna kontrola): vidljiv preduslov koji fali ostaje u odgovoru,
    // a vidljiv preduslov koji je Ana već uspešno uradila se ne navodi.
    [Test]
    public async Task Start_WhenVisiblePrerequisiteIsMissing_ReportsVisibleId()
    {
        var done = NewAssignment(AssignmentScope.Course, groupId: null);
        var target = NewAssignment(AssignmentScope.Course, groupId: null);
        _assignments.Add(done, target);
        await RequireAsync(target, _prerequisite.Id);
        await RequireAsync(target, done.Id);
        _outcomes.Inner.AddPassed(Ana, done.Id);

        var result = await Build(_groups).StartAttemptAsync(target.Id, Ana, Guid.NewGuid());

        Assert.Multiple(() =>
        {
            Assert.That(result.IsStarted, Is.False);
            Assert.That(result.ReasonCode, Is.EqualTo(PrerequisiteReasonCodes.NotMet));
            Assert.That(result.MissingAssignmentIds, Is.EqualTo(new[] { _prerequisite.Id }));
            Assert.That(result.MissingAssignmentIds, Does.Not.Contain(done.Id));
            Assert.That(_attempts.StartCalls, Is.EqualTo(0));
        });
    }

    // P2-T06: arhivirana dodela nije u ASN-02 listi (ASN-10), pa se ni pri startu ne navodi,
    // ali i dalje blokira, isto kao u prikazu „zaključano“.
    [Test]
    public async Task Start_WhenMissingPrerequisiteIsArchived_MatchesLockListAndDoesNotRevealId()
    {
        var archived = new Assignment(
            Guid.NewGuid(),
            Course,
            "revision-" + Guid.NewGuid().ToString("N"),
            DateTimeOffset.UtcNow.AddDays(-10),
            DateTimeOffset.UtcNow.AddDays(-5),
            3,
            AssignmentScope.Course,
            status: AssignmentStatus.Archived);
        var target = NewAssignment(AssignmentScope.Course, groupId: null);
        _assignments.Add(archived, target);
        await RequireAsync(target, archived.Id);

        var list = await StudentList(_groups).GetForStudentAsync(Ana);
        var locks = await new AssignmentLockService(_store, _outcomes).GetLockStatusesAsync(Ana, list.Value!);

        var result = await Build(_groups).StartAttemptAsync(target.Id, Ana, Guid.NewGuid());

        Assert.Multiple(() =>
        {
            Assert.That(locks.Value![target.Id].IsLocked, Is.True);
            Assert.That(result.ReasonCode, Is.EqualTo(PrerequisiteReasonCodes.NotMet));
            Assert.That(result.MissingAssignmentIds, Is.EquivalentTo(locks.Value[target.Id].MissingAssignmentIds));
            Assert.That(result.MissingAssignmentIds, Does.Not.Contain(archived.Id));
            Assert.That(_attempts.StartCalls, Is.EqualTo(0));
        });
    }

    private async Task RequireAsync(Assignment assignment, Guid requiredAssignmentId)
    {
        var created = AssignmentPrerequisite.Create(
            Course, assignment.Id, requiredAssignmentId, CompletionRequirement.Passed, "teacher", DateTimeOffset.UtcNow);
        Assert.That(created.Value, Is.Not.Null);
        await _store.AddAsync(created.Value!);
        _store.ResetCounters();
    }

    // ASN-02 lista studenta, sastavljena kao u Program.cs: upisi + provera grupe tima 13.
    private MyAssignmentsService StudentList(IGroupMembership groups)
        => new(
            _courses,
            _assignments,
            visibility: new VisibleAssignmentsService(_assignments, _enrollment, groups, SilentLog()));

    private static LoggingAssignmentVisibilityLog SilentLog()
        => new(NullLogger<LoggingAssignmentVisibilityLog>.Instance);

    // ===================================================================================
    // P4: otkazivanje zavisnosti i neuspešno pokretanje (fail closed).
    // Postojeći ugovor (#543): očekivana odbijanja su StartAttemptResult, a izuzeci zavisnosti i
    // StartAttemptService tima 15 prolaze netaknuti (tim 15 ih u kontroleru mapira u 403/409/503).
    // Zato ovi testovi traže: isti izuzetak (nije umotan, nije pretvoren u "uspeh" ili "otključano"),
    // nijedan pokušaj, i nijedan poziv zavisnosti posle mesta pada.
    // ===================================================================================

    // P4-T01: skladište preduslova pukne. Nema ishoda, nema unutrašnjeg servisa, nema pokušaja.
    [Test]
    public async Task Start_WhenPrerequisiteStoreThrows_CreatesNoAttempt()
    {
        var (target, _) = await LockedTargetWithHiddenPrerequisiteAsync();
        var error = new InvalidOperationException("prerequisite store down");
        _store.ReadError = error;
        var service = Build(_groups);

        var thrown = Assert.ThrowsAsync<InvalidOperationException>(
            async () => await service.StartAttemptAsync(target.Id, Ana, Guid.NewGuid()));

        Assert.Multiple(() =>
        {
            Assert.That(thrown, Is.SameAs(error));
            Assert.That(_outcomes.Calls, Is.EqualTo(0), "čitač ishoda");
            Assert.That(_innerAuthorization.Calls, Is.EqualTo(0), "StartAttemptService tima 15");
            Assert.That(_attempts.StartCalls, Is.EqualTo(0));
        });
    }

    // P4-T02: čitač ishoda (ATT/EVAL) pukne usred provere. Dodela se ne smatra otključanom.
    [Test]
    public async Task Start_WhenOutcomeReaderThrows_CreatesNoAttempt()
    {
        var (target, _) = await LockedTargetWithHiddenPrerequisiteAsync();
        var error = new TimeoutException("attempt outcomes unavailable");
        _outcomes.Error = error;
        var service = Build(_groups);

        var thrown = Assert.ThrowsAsync<TimeoutException>(
            async () => await service.StartAttemptAsync(target.Id, Ana, Guid.NewGuid()));

        Assert.Multiple(() =>
        {
            Assert.That(thrown, Is.SameAs(error));
            Assert.That(_innerAuthorization.Calls, Is.EqualTo(0), "StartAttemptService tima 15");
            Assert.That(_attempts.StartCalls, Is.EqualTo(0));
        });
    }

    // P4-T03: čitač ishoda nema podatke (null). To nije "urađeno": gate i pokretanje ostaju zaključani.
    // Domen to već pokriva (CompletionPolicyTests.MissingAttemptSource_UnlocksNothing); ovde se proverava spoj u gate-u.
    [Test]
    public async Task Gate_WhenOutcomeReaderReturnsNull_StaysLocked()
    {
        var target = NewAssignment(AssignmentScope.Course, groupId: null);
        _assignments.Add(target);
        await RequireAsync(target, _prerequisite.Id);
        _outcomes.Inner.AddPassed(Ana, _prerequisite.Id); // postoji uspeh, ali čitač ga ne vraća
        _outcomes.ReturnNull = true;

        var check = await new AssignmentPrerequisiteGate(_store, _outcomes).CheckAsync(Ana, target);
        var result = await Build(_groups).StartAttemptAsync(target.Id, Ana, Guid.NewGuid());

        Assert.Multiple(() =>
        {
            Assert.That(check.IsUnlocked, Is.False);
            Assert.That(check.MissingAssignmentIds, Is.EqualTo(new[] { _prerequisite.Id }));
            Assert.That(result.IsStarted, Is.False);
            Assert.That(result.ReasonCode, Is.EqualTo(PrerequisiteReasonCodes.NotMet));
            Assert.That(_attempts.StartCalls, Is.EqualTo(0));
        });
    }

    // P4-T04: autorizacija ne može da odluči (pukne). Preduslovi se ne čitaju, pokušaj se ne pravi.
    [Test]
    public async Task Start_WhenAuthorizationThrows_GateAndStoreAreNotCalled()
    {
        var (target, _) = await LockedTargetWithHiddenPrerequisiteAsync();
        var error = new InvalidOperationException("access decision unavailable");
        var list = new FailingStudentAssignments(error: null);
        var service = Build(_groups, authorization: new ThrowingStartAuthorization(error), studentAssignments: list);

        var thrown = Assert.ThrowsAsync<InvalidOperationException>(
            async () => await service.StartAttemptAsync(target.Id, Ana, Guid.NewGuid()));

        Assert.Multiple(() =>
        {
            Assert.That(thrown, Is.SameAs(error));
            Assert.That(_store.ReadCalls, Is.EqualTo(0), "skladište preduslova");
            Assert.That(_outcomes.Calls, Is.EqualTo(0), "čitač ishoda");
            Assert.That(list.Calls, Is.EqualTo(0), "ASN-02 lista");
            Assert.That(_innerAuthorization.Calls, Is.EqualTo(0), "StartAttemptService tima 15");
            Assert.That(_attempts.StartCalls, Is.EqualTo(0));
        });
    }

    // P4-T05: ASN-02 lista pukne dok se filtriraju ID-jevi (P2). Ne vraća se nikakav rezultat sa ID-jevima
    // (ni skriveni ni nefiltriran spisak), a pokušaj se ne pravi.
    [Test]
    public async Task Start_WhenStudentAssignmentListThrows_DoesNotRevealMissingIds_OrCreateAttempt()
    {
        var (target, _) = await LockedTargetWithHiddenPrerequisiteAsync();
        var error = new InvalidOperationException("membership reader down");
        var list = new FailingStudentAssignments(error);
        var service = Build(_groups, studentAssignments: list);

        var thrown = Assert.ThrowsAsync<InvalidOperationException>(
            async () => await service.StartAttemptAsync(target.Id, Ana, Guid.NewGuid()));

        Assert.Multiple(() =>
        {
            Assert.That(thrown, Is.SameAs(error));
            Assert.That(list.Calls, Is.EqualTo(1));
            Assert.That(_innerAuthorization.Calls, Is.EqualTo(0), "StartAttemptService tima 15");
            Assert.That(_attempts.StartCalls, Is.EqualTo(0));
        });
    }

    // P4-T05b: ASN-02 lista vrati "nedostupno" (van Developmenta danas uvek). Dodela ostaje zaključana,
    // a ne navodi se nijedan ID, ni vidljivi ni skriveni.
    [Test]
    public async Task Start_WhenStudentAssignmentListUnavailable_StaysLocked_AndRevealsNoIds()
    {
        var (target, hidden) = await LockedTargetWithHiddenPrerequisiteAsync();
        var list = new FailingStudentAssignments(error: null);

        var result = await Build(_groups, studentAssignments: list).StartAttemptAsync(target.Id, Ana, Guid.NewGuid());

        Assert.Multiple(() =>
        {
            Assert.That(result.IsStarted, Is.False);
            Assert.That(result.ReasonCode, Is.EqualTo(PrerequisiteReasonCodes.NotMet));
            Assert.That(result.MissingAssignmentIds, Is.Empty);
            Assert.That(result.MissingAssignmentIds, Does.Not.Contain(hidden.Id));
            Assert.That(_attempts.StartCalls, Is.EqualTo(0));
        });
    }

    // P4-T06: limit pokušaja (pravilo tima 15, ne menjamo ga). Nema "Started" rezultata, ništa novo nije upisano.
    [Test]
    public void Start_WhenAttemptLimitReached_ReturnsNoStartedResult()
    {
        _attempts.LimitReached = true;
        var service = Build(_groups);

        Assert.ThrowsAsync<InvalidOperationException>(
            async () => await service.StartAttemptAsync(_prerequisite.Id, Ana, Guid.NewGuid()));

        Assert.Multiple(() =>
        {
            Assert.That(_attempts.StartCalls, Is.EqualTo(1), "limit odlučuje skladište tima 15");
            Assert.That(_attempts.Persisted, Is.EqualTo(0));
        });
    }

    // P4-T07: skladište pokušaja pukne. Izuzetak izlazi netaknut, nema lažnog uspeha.
    // Napomena: lažnjak ne može da dokaže rollback prave baze; to je posao testa nad PostgreSQL-om (celina 5).
    [Test]
    public void Start_WhenAttemptStoreThrows_DoesNotReportStarted()
    {
        var error = new TimeoutException("attempt store down");
        _attempts.Error = error;
        var service = Build(_groups);

        var thrown = Assert.ThrowsAsync<TimeoutException>(
            async () => await service.StartAttemptAsync(_prerequisite.Id, Ana, Guid.NewGuid()));

        Assert.Multiple(() =>
        {
            Assert.That(thrown, Is.SameAs(error));
            Assert.That(_attempts.StartCalls, Is.EqualTo(1));
            Assert.That(_attempts.Persisted, Is.EqualTo(0));
        });
    }

    // P4-T08: otkazan zahtev. Token stiže do skladišta preduslova, OperationCanceledException izlazi
    // (ne postaje "odbijeno" ni "nedostupno"), a ishodi i pokušaj se ne diraju.
    [Test]
    public async Task Start_WhenCancelled_CreatesNoAttempt()
    {
        var (target, _) = await LockedTargetWithHiddenPrerequisiteAsync();
        var service = Build(_groups);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Assert.That(
            async () => await service.StartAttemptAsync(target.Id, Ana, Guid.NewGuid(), cancellation.Token),
            Throws.InstanceOf<OperationCanceledException>());

        Assert.Multiple(() =>
        {
            Assert.That(_store.ReadCalls, Is.EqualTo(1), "token je stigao do skladišta preduslova");
            Assert.That(_outcomes.Calls, Is.EqualTo(0), "čitač ishoda");
            Assert.That(_innerAuthorization.Calls, Is.EqualTo(0), "StartAttemptService tima 15");
            Assert.That(_attempts.StartCalls, Is.EqualTo(0));
        });
    }

    // P4-T08b: otkazivanje tokom P2 filtera takođe izlazi kao OperationCanceledException, bez ID-jeva.
    [Test]
    public async Task Start_WhenCancelledDuringVisibilityFilter_PropagatesCancellation()
    {
        var (target, _) = await LockedTargetWithHiddenPrerequisiteAsync();
        var list = new FailingStudentAssignments(new OperationCanceledException());
        var service = Build(_groups, studentAssignments: list);

        Assert.That(
            async () => await service.StartAttemptAsync(target.Id, Ana, Guid.NewGuid()),
            Throws.InstanceOf<OperationCanceledException>());

        Assert.That(_attempts.StartCalls, Is.EqualTo(0));
    }

    // P4-T10: preduslovi su ispunjeni, ali StartAttemptService tima 15 odbije (npr. pravo je u međuvremenu
    // oduzeto). Odbijanje ostaje odbijanje: nema izmišljenog AttemptId-a ni "Started" rezultata.
    // (Nedostupna dodela je već pokrivena testom
    // GuardedStartAttemptServiceTests.Start_WhenPrerequisiteMetButAssignmentNotYetAvailable_InnerServiceStillDenies.)
    [Test]
    public void Start_WhenInnerServiceRejects_DoesNotReportStarted()
    {
        _innerAuthorization.Allow = false;
        var service = Build(_groups);

        Assert.ThrowsAsync<UnauthorizedAccessException>(
            async () => await service.StartAttemptAsync(_prerequisite.Id, Ana, Guid.NewGuid()));

        Assert.Multiple(() =>
        {
            Assert.That(_innerAuthorization.Calls, Is.EqualTo(1));
            Assert.That(_attempts.StartCalls, Is.EqualTo(0));
            Assert.That(_attempts.Persisted, Is.EqualTo(0));
        });
    }

    // P4-T11 (završni pregled): ni sama dodela ne može da se učita (repozitorijum tima 15 pukne). Izuzetak izlazi
    // netaknut i ne postaje "odbijeno" ni "nema dodele"; autorizacija, vidljivost, preduslovi i pokušaj se ne diraju.
    [Test]
    public void Start_WhenAssignmentRepositoryThrows_PropagatesError_AndTouchesNothingElse()
    {
        var error = new TimeoutException("assignment storage down");
        var authorization = new CourseStartAuthorization(Course);
        var list = new FailingStudentAssignments(error: null);
        var repository = new ThrowingAssignmentRepository(error);
        var visibility = new AssignmentLookupService(
            repository,
            _enrollment,
            _groups,
            new LoggingAssignmentVisibilityLog(NullLogger<LoggingAssignmentVisibilityLog>.Instance));
        var service = new GuardedStartAttemptService(
            repository,
            authorization,
            visibility,
            list,
            new AssignmentPrerequisiteGate(_store, _outcomes),
            new StartAttemptService(repository, _attempts, _innerAuthorization, _groups));

        var thrown = Assert.ThrowsAsync<TimeoutException>(
            async () => await service.StartAttemptAsync(_groupLocked.Id, Marko, Guid.NewGuid()));

        Assert.Multiple(() =>
        {
            Assert.That(thrown, Is.SameAs(error));
            Assert.That(repository.Calls, Is.EqualTo(1));
            Assert.That(authorization.Calls, Is.EqualTo(0), "autorizacija");
            Assert.That(list.Calls, Is.EqualTo(0), "ASN-02 lista");
            Assert.That(_store.ReadCalls, Is.EqualTo(0), "skladište preduslova");
            Assert.That(_outcomes.Calls, Is.EqualTo(0), "čitač ishoda");
            Assert.That(_innerAuthorization.Calls, Is.EqualTo(0), "StartAttemptService tima 15");
            Assert.That(_attempts.StartCalls, Is.EqualTo(0));
        });
    }

    // Repozitorijum dodela koji pukne pri svakom čitanju.
    private sealed class ThrowingAssignmentRepository(Exception error) : IAssignmentRepository
    {
        public int Calls { get; private set; }

        public ValueTask<Assignment?> GetByIdAsync(Guid assignmentId, CancellationToken cancellationToken = default)
        {
            Calls++;
            return ValueTask.FromException<Assignment?>(error);
        }

        public ValueTask<IReadOnlyList<Assignment>> GetForCoursesAsync(
            IReadOnlyCollection<string> courseIds,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            return ValueTask.FromException<IReadOnlyList<Assignment>>(error);
        }

        public ValueTask AddAsync(Assignment assignment, CancellationToken cancellationToken = default) =>
            ValueTask.FromException(error);

        public ValueTask UpdateAsync(Assignment assignment, CancellationToken cancellationToken = default) =>
            ValueTask.FromException(error);
    }

    // Dodela za ceo kurs (Ana je vidi), zaključana vidljivim (_prerequisite) i skrivenim (grupa g2) preduslovom.
    private async Task<(Assignment Target, Assignment Hidden)> LockedTargetWithHiddenPrerequisiteAsync()
    {
        var hidden = NewAssignment(AssignmentScope.Group, GroupG2);
        var target = NewAssignment(AssignmentScope.Course, groupId: null);
        _assignments.Add(hidden, target);
        await RequireAsync(target, _prerequisite.Id);
        await RequireAsync(target, hidden.Id);
        return (target, hidden);
    }

    // P1b (nalaz Kristine Pavlović): jedan kod za svako odbijanje pristupa. Nepostojeća dodela, dodela koju student
    // ne vidi (grupa, upis) i dodela bez prava pokretanja daju isti access_denied, da se ne otkrije da dodela postoji.
    // (GET /api/assignments/{id} tima 13 i dalje vraća svoj 404 not_found; ovo važi samo za pokretanje.)
    private const string UniformDenialCode = PrerequisiteReasonCodes.AccessDenied;

    // authorization i studentAssignments se zadaju samo u P4 testovima (zavisnost koja pukne).
    private GuardedStartAttemptService Build(
        IGroupMembership groups,
        IStartAttemptAuthorization? authorization = null,
        IMyAssignmentsService? studentAssignments = null)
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
        return new GuardedStartAttemptService(
            _assignments,
            authorization ?? new StartCheckAuthorization(true),
            visibility,
            studentAssignments ?? StudentList(groups),
            gate,
            inner);
    }

    private static Assignment NewAssignment(AssignmentScope scope, string? groupId, string course = Course)
        => new(
            Guid.NewGuid(),
            course,
            "revision-" + Guid.NewGuid().ToString("N"),
            DateTimeOffset.UtcNow.AddDays(-1),
            DateTimeOffset.UtcNow.AddDays(7),
            3,
            scope,
            groupId: groupId);

    // Broji pozive autorizacije unutrašnjeg StartAttemptService: tako se vidi da li je on uopšte pozvan.
    // Allow = false glumi da tim 15 u svom servisu odbije zahtev koji je naša provera propustila.
    private sealed class CountingStartAuthorization : IStartAttemptAuthorization
    {
        public int Calls { get; private set; }

        public bool Allow { get; set; } = true;

        public ValueTask<bool> CanStartAsync(
            string studentId,
            Guid assignmentId,
            string courseId,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            return ValueTask.FromResult(Allow);
        }
    }

    // Autorizacija pokretanja na nivou kursa: dozvoljava samo navedene kurseve i broji pozive.
    private sealed class CourseStartAuthorization : IStartAttemptAuthorization
    {
        private readonly HashSet<string> _courses;

        public CourseStartAuthorization(params string[] courses)
        {
            _courses = new HashSet<string>(courses, StringComparer.Ordinal);
        }

        public int Calls { get; private set; }

        public ValueTask<bool> CanStartAsync(
            string studentId,
            Guid assignmentId,
            string courseId,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            return ValueTask.FromResult(_courses.Contains(courseId));
        }
    }

    // Spoljna autorizacija koja pukne (npr. nedostupan Access/Identity).
    private sealed class ThrowingStartAuthorization : IStartAttemptAuthorization
    {
        private readonly Exception _error;

        public ThrowingStartAuthorization(Exception error)
        {
            _error = error;
        }

        public ValueTask<bool> CanStartAsync(
            string studentId,
            Guid assignmentId,
            string courseId,
            CancellationToken cancellationToken = default)
            => ValueTask.FromException<bool>(_error);
    }

    // Skladište pokušaja: broji pozive i upise. Result = null znači "limit dostignut, ništa nije upisano"
    // (ugovor IAttemptStore tima 15); Error glumi pad baze. Ovo je lažnjak: ne dokazuje rollback prave baze.
    private sealed class CountingAttemptStore : IAttemptStore
    {
        public int StartCalls { get; private set; }

        public int Persisted { get; private set; }

        public bool LimitReached { get; set; }

        public Exception? Error { get; set; }

        public ValueTask<Guid?> TryStartAsync(
            Guid assignmentId,
            string studentId,
            string publishedLabRevisionId,
            int maxAttempts,
            Guid requestId,
            CancellationToken cancellationToken = default)
        {
            StartCalls++;

            if (Error is not null)
            {
                return ValueTask.FromException<Guid?>(Error);
            }

            if (LimitReached)
            {
                return ValueTask.FromResult<Guid?>(null);
            }

            Persisted++;
            return ValueTask.FromResult<Guid?>(Guid.NewGuid());
        }
    }

    // ASN-02 lista koja pukne ili vrati "nedostupno": za P2 filter u P4 testovima.
    private sealed class FailingStudentAssignments : IMyAssignmentsService
    {
        private readonly Exception? _error;

        public FailingStudentAssignments(Exception? error)
        {
            _error = error;
        }

        public int Calls { get; private set; }

        public ValueTask<OverviewResult<IReadOnlyList<StudentAssignmentView>>> GetForStudentAsync(
            string studentId,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            return _error is not null
                ? ValueTask.FromException<OverviewResult<IReadOnlyList<StudentAssignmentView>>>(_error)
                : ValueTask.FromResult(
                    OverviewResult<IReadOnlyList<StudentAssignmentView>>.Unavailable(nameof(IMyAssignmentsService)));
        }
    }

    // Pravo memorijsko skladište preduslova, uz brojanje čitanja.
    // Poštuje otkazivanje; ReadError glumi nedostupnu bazu preduslova.
    private sealed class SpyPrerequisiteStore : IAssignmentPrerequisiteStore
    {
        private readonly InMemoryAssignmentPrerequisiteStore _inner = new();

        public int ReadCalls { get; private set; }

        public Exception? ReadError { get; set; }

        public void ResetCounters() => ReadCalls = 0;

        public ValueTask<IReadOnlyList<AssignmentPrerequisite>> GetForCourseAsync(
            string courseId,
            CancellationToken cancellationToken = default)
        {
            ReadCalls++;
            cancellationToken.ThrowIfCancellationRequested();
            return ReadError is not null
                ? ValueTask.FromException<IReadOnlyList<AssignmentPrerequisite>>(ReadError)
                : _inner.GetForCourseAsync(courseId, cancellationToken);
        }

        public ValueTask<IReadOnlyList<AssignmentPrerequisite>> GetForAssignmentAsync(
            Guid assignmentId,
            CancellationToken cancellationToken = default)
        {
            ReadCalls++;
            cancellationToken.ThrowIfCancellationRequested();
            return ReadError is not null
                ? ValueTask.FromException<IReadOnlyList<AssignmentPrerequisite>>(ReadError)
                : _inner.GetForAssignmentAsync(assignmentId, cancellationToken);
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
    // Error glumi nedostupan ATT/EVAL, ReturnNull izvor koji nema podatke.
    private sealed class SpyOutcomeReader : IAttemptOutcomeReader
    {
        public InMemoryAttemptOutcomeReader Inner { get; } = new();

        public int Calls { get; private set; }

        public List<string> RequestedStudentIds { get; } = new();

        public Exception? Error { get; set; }

        public bool ReturnNull { get; set; }

        public ValueTask<IReadOnlyList<AttemptOutcomeSnapshot>> GetForStudentAsync(
            string studentId,
            IReadOnlyCollection<Guid> assignmentIds,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            RequestedStudentIds.Add(studentId);
            cancellationToken.ThrowIfCancellationRequested();

            if (Error is not null)
            {
                return ValueTask.FromException<IReadOnlyList<AttemptOutcomeSnapshot>>(Error);
            }

            return ReturnNull
                ? ValueTask.FromResult<IReadOnlyList<AttemptOutcomeSnapshot>>(null!)
                : Inner.GetForStudentAsync(studentId, assignmentIds, cancellationToken);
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
