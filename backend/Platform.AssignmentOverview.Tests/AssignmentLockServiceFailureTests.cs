using Platform.AssignmentOverview.Application;
using Platform.AssignmentOverview.Domain;
using Platform.AssignmentPrerequisites.Contracts;
using Platform.AssignmentPrerequisites.Domain;
using Platform.AssignmentPrerequisites.Infrastructure;
using Platform.Assignments.Domain.Enums;

namespace Platform.AssignmentOverview.Tests;

// ASN-07 TIM 16 (Dimitrije Pešić): nalaz P4 za prikaz „zaključano“ u ASN-02 listi.
// Ugovor ASN-02 za nedostupnu zavisnost već postoji: OverviewResult.Unavailable(ugovor),
// a GET /api/me/assignments ga pretvara u 503 service_unavailable bez liste i bez detalja greške.
// Ovi testovi traže da i pad skladišta preduslova ili čitača ishoda ide tim putem,
// umesto neuhvaćenog izuzetka (500), a da otkazivanje i dalje izlazi kao otkazivanje.
[TestFixture]
public sealed class AssignmentLockServiceFailureTests
{
    private const string Course = "course-oib";
    private const string Student = "student-ana";

    private static readonly Guid Lab1 = Guid.Parse("20000000-0000-0000-0000-000000000001");
    private static readonly Guid Lab2 = Guid.Parse("20000000-0000-0000-0000-000000000002");

    private FailingPrerequisiteStore _store = null!;
    private FailingOutcomeReader _outcomes = null!;
    private AssignmentLockService _service = null!;

    [SetUp]
    public async Task SetUp()
    {
        _store = new FailingPrerequisiteStore();
        _outcomes = new FailingOutcomeReader();
        _service = new AssignmentLockService(_store, _outcomes);

        PrerequisiteResult created = AssignmentPrerequisite.Create(
            Course, Lab2, Lab1, CompletionRequirement.Passed, "teacher-1", DateTimeOffset.UtcNow);
        Assert.That(created.IsSuccess, Is.True);
        await _store.AddAsync(created.Value!);
    }

    // P4-T09: skladište preduslova pukne. Kontrolisano "nedostupno", bez statusa zaključanosti.
    [Test]
    public async Task LockStatuses_WhenStoreThrows_ReturnsUnavailable()
    {
        _store.ReadError = new InvalidOperationException("prerequisite store down");

        var result = await _service.GetLockStatusesAsync(Student, [View(Lab1), View(Lab2)]);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccess, Is.False);
            Assert.That(result.Status, Is.EqualTo(OverviewStatus.DependencyUnavailable));
            Assert.That(result.UnavailableContract, Is.EqualTo(nameof(IAssignmentPrerequisiteStore)));
            Assert.That(result.Value, Is.Null);
            Assert.That(_outcomes.Calls, Is.EqualTo(0));
        });
    }

    // P4-T09b: čitač ishoda pukne. Kontrolisano "nedostupno"; nijedna dodela se ne prikazuje kao otključana.
    [Test]
    public async Task LockStatuses_WhenOutcomeReaderThrows_ReturnsUnavailable()
    {
        _outcomes.Error = new TimeoutException("attempt outcomes unavailable");

        var result = await _service.GetLockStatusesAsync(Student, [View(Lab1), View(Lab2)]);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccess, Is.False);
            Assert.That(result.Status, Is.EqualTo(OverviewStatus.DependencyUnavailable));
            Assert.That(result.UnavailableContract, Is.EqualTo(nameof(IAttemptOutcomeReader)));
            Assert.That(result.Value, Is.Null);
        });
    }

    // P4-T09c: otkazivanje se ne pretvara u "nedostupno".
    [Test]
    public void LockStatuses_WhenCancelled_PropagatesCancellation()
    {
        _store.ReadError = new OperationCanceledException();

        Assert.That(
            async () => await _service.GetLockStatusesAsync(Student, [View(Lab1), View(Lab2)]),
            Throws.InstanceOf<OperationCanceledException>());
    }

    // P4-T09d: čitač ishoda nema podatke (null). To nije "urađeno": dodela ostaje zaključana.
    [Test]
    public async Task LockStatuses_WhenOutcomeReaderReturnsNull_StaysLocked()
    {
        _outcomes.ReturnNull = true;

        var result = await _service.GetLockStatusesAsync(Student, [View(Lab1), View(Lab2)]);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccess, Is.True);
            Assert.That(result.Value![Lab2].IsLocked, Is.True);
            Assert.That(result.Value[Lab2].MissingAssignmentIds, Is.EqualTo(new[] { Lab1 }));
        });
    }

    private static StudentAssignmentView View(Guid assignmentId) =>
        new(assignmentId, Course, "rev-test", null, DateTimeOffset.UtcNow.AddDays(7), 3,
            AssignmentAvailability.Available);

    // Memorijsko skladište preduslova; ReadError glumi nedostupnu bazu.
    private sealed class FailingPrerequisiteStore : IAssignmentPrerequisiteStore
    {
        private readonly InMemoryAssignmentPrerequisiteStore _inner = new();

        public Exception? ReadError { get; set; }

        public ValueTask<IReadOnlyList<AssignmentPrerequisite>> GetForCourseAsync(
            string courseId,
            CancellationToken cancellationToken = default)
            => ReadError is not null
                ? ValueTask.FromException<IReadOnlyList<AssignmentPrerequisite>>(ReadError)
                : _inner.GetForCourseAsync(courseId, cancellationToken);

        public ValueTask<IReadOnlyList<AssignmentPrerequisite>> GetForAssignmentAsync(
            Guid assignmentId,
            CancellationToken cancellationToken = default)
            => ReadError is not null
                ? ValueTask.FromException<IReadOnlyList<AssignmentPrerequisite>>(ReadError)
                : _inner.GetForAssignmentAsync(assignmentId, cancellationToken);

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

    // Čitač ishoda bez uspešnih pokušaja; Error glumi nedostupan ATT/EVAL, ReturnNull izvor bez podataka.
    private sealed class FailingOutcomeReader : IAttemptOutcomeReader
    {
        public int Calls { get; private set; }

        public Exception? Error { get; set; }

        public bool ReturnNull { get; set; }

        public ValueTask<IReadOnlyList<AttemptOutcomeSnapshot>> GetForStudentAsync(
            string studentId,
            IReadOnlyCollection<Guid> assignmentIds,
            CancellationToken cancellationToken = default)
        {
            Calls++;

            if (Error is not null)
            {
                return ValueTask.FromException<IReadOnlyList<AttemptOutcomeSnapshot>>(Error);
            }

            return ValueTask.FromResult<IReadOnlyList<AttemptOutcomeSnapshot>>(
                ReturnNull ? null! : Array.Empty<AttemptOutcomeSnapshot>());
        }
    }
}
