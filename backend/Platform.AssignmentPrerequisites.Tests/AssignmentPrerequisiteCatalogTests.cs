using Platform.AssignmentPrerequisites.Application;
using Platform.AssignmentPrerequisites.Domain;
using Platform.AssignmentPrerequisites.Infrastructure;
using Platform.AssignmentPrerequisites.Tests.Support;
using static Platform.AssignmentPrerequisites.Tests.Support.TestData;

namespace Platform.AssignmentPrerequisites.Tests;

[TestFixture]
public class AssignmentPrerequisiteCatalogTests
{
    private InMemoryAssignmentPrerequisiteStore _store = null!;
    private AssignmentPrerequisiteCatalog _catalog = null!;

    [SetUp]
    public void SetUp()
    {
        _store = new InMemoryAssignmentPrerequisiteStore();
        var assignments = new FakeAssignmentRepository(
            AssignmentIn(AssignmentA, Course),
            AssignmentIn(AssignmentB, Course),
            AssignmentIn(AssignmentC, Course),
            AssignmentIn(AssignmentOtherCourse, OtherCourse));
        _catalog = new AssignmentPrerequisiteCatalog(_store, assignments, new FixedClock(Now));
    }

    [Test]
    public async Task ValidPrerequisite_IsAdded_AndCanBeRead()
    {
        AddPrerequisiteOutcome outcome = await _catalog.AddAsync(Request(AssignmentB, AssignmentA));
        IReadOnlyList<AssignmentPrerequisite> forB = await _catalog.GetForAssignmentAsync(AssignmentB);

        Assert.That(outcome, Is.EqualTo(AddPrerequisiteOutcome.Added));
        Assert.That(forB.Select(p => p.RequiredAssignmentId), Is.EqualTo(new[] { AssignmentA }));
        Assert.That(forB[0].CreatedAtUtc, Is.EqualTo(Now));
    }

    [Test]
    public async Task Duplicate_IsRejected_AndStoredOnce()
    {
        await _catalog.AddAsync(Request(AssignmentB, AssignmentA));

        AddPrerequisiteOutcome outcome = await _catalog.AddAsync(Request(AssignmentB, AssignmentA));

        Assert.That(outcome, Is.EqualTo(AddPrerequisiteOutcome.Duplicate));
        Assert.That(await _store.GetForCourseAsync(Course), Has.Count.EqualTo(1));
    }

    [Test]
    public async Task Cycle_IsRejected_AndNothingIsWritten()
    {
        await _catalog.AddAsync(Request(AssignmentB, AssignmentA));
        await _catalog.AddAsync(Request(AssignmentC, AssignmentB));

        AddPrerequisiteOutcome outcome = await _catalog.AddAsync(Request(AssignmentA, AssignmentC));

        Assert.That(outcome, Is.EqualTo(AddPrerequisiteOutcome.WouldCreateCycle));
        Assert.That(await _store.GetForAssignmentAsync(AssignmentA), Is.Empty);
    }

    [Test]
    public async Task RequiredAssignmentFromOtherCourse_IsRejected()
    {
        AddPrerequisiteOutcome outcome = await _catalog.AddAsync(Request(AssignmentB, AssignmentOtherCourse));

        Assert.That(outcome, Is.EqualTo(AddPrerequisiteOutcome.AssignmentNotInCourse));
        Assert.That(await _store.GetForCourseAsync(Course), Is.Empty);
    }

    [Test]
    public async Task CourseIdThatDoesNotMatchAssignments_IsRejected()
    {
        AddPrerequisiteOutcome outcome = await _catalog.AddAsync(
            Request(AssignmentB, AssignmentA, course: OtherCourse));

        Assert.That(outcome, Is.EqualTo(AddPrerequisiteOutcome.AssignmentNotInCourse));
        Assert.That(await _store.GetForCourseAsync(OtherCourse), Is.Empty);
    }

    [Test]
    public async Task UnknownAssignment_IsRejected()
    {
        AddPrerequisiteOutcome outcome = await _catalog.AddAsync(Request(Guid.NewGuid(), AssignmentA));

        Assert.That(outcome, Is.EqualTo(AddPrerequisiteOutcome.AssignmentNotInCourse));
    }

    // Negativni: neispravan unos se vraća kao ishod, ništa se ne upisuje i ništa se ne baca.
    [Test]
    public async Task InvalidInput_IsRejected_WithoutException()
    {
        AddPrerequisiteOutcome[] outcomes =
        [
            await _catalog.AddAsync(null),
            await _catalog.AddAsync(Request(AssignmentA, AssignmentA)),
            await _catalog.AddAsync(Request(Guid.Empty, AssignmentA)),
            await _catalog.AddAsync(Request(AssignmentB, AssignmentA, course: "course-oib'; --")),
            await _catalog.AddAsync(Request(AssignmentB, AssignmentA, requirement: (CompletionRequirement)99)),
            await _catalog.AddAsync(Request(AssignmentB, AssignmentA, createdBy: null))
        ];

        Assert.That(outcomes, Is.All.EqualTo(AddPrerequisiteOutcome.InvalidInput));
        Assert.That(await _store.GetForCourseAsync(Course), Is.Empty);
    }

    [Test]
    public async Task Remove_DeletesOnlyThatRelation()
    {
        await _catalog.AddAsync(Request(AssignmentC, AssignmentA));
        await _catalog.AddAsync(Request(AssignmentC, AssignmentB));

        bool removed = await _catalog.RemoveAsync(AssignmentC, AssignmentA);
        bool removedAgain = await _catalog.RemoveAsync(AssignmentC, AssignmentA);
        IReadOnlyList<AssignmentPrerequisite> left = await _catalog.GetForAssignmentAsync(AssignmentC);

        Assert.Multiple(() =>
        {
            Assert.That(removed, Is.True);
            Assert.That(removedAgain, Is.False);
            Assert.That(left.Select(p => p.RequiredAssignmentId), Is.EqualTo(new[] { AssignmentB }));
        });
    }

    [Test]
    public async Task EmptyAssignmentId_ReturnsNothing_WithoutException()
    {
        await _catalog.AddAsync(Request(AssignmentB, AssignmentA));

        IReadOnlyList<AssignmentPrerequisite> read = await _catalog.GetForAssignmentAsync(Guid.Empty);
        bool removedEmptyAssignment = await _catalog.RemoveAsync(Guid.Empty, AssignmentA);
        bool removedEmptyRequired = await _catalog.RemoveAsync(AssignmentB, Guid.Empty);

        Assert.Multiple(() =>
        {
            Assert.That(read, Is.Empty);
            Assert.That(removedEmptyAssignment, Is.False);
            Assert.That(removedEmptyRequired, Is.False);
        });
        Assert.That(await _store.GetForCourseAsync(Course), Has.Count.EqualTo(1));
    }

    // Dva nastavnika u isto vreme dodaju A→B i B→A: samo jedan uspe, ciklus ne nastaje.
    [Test]
    public async Task ConcurrentOppositeLinks_OnlyOneIsAdded()
    {
        AddPrerequisiteOutcome[] outcomes = await Task.WhenAll(
            Task.Run(() => _catalog.AddAsync(Request(AssignmentA, AssignmentB)).AsTask()),
            Task.Run(() => _catalog.AddAsync(Request(AssignmentB, AssignmentA)).AsTask()));

        Assert.That(outcomes, Is.EquivalentTo(new[]
        {
            AddPrerequisiteOutcome.Added,
            AddPrerequisiteOutcome.WouldCreateCycle
        }));
        Assert.That(await _store.GetForCourseAsync(Course), Has.Count.EqualTo(1));
    }
}
