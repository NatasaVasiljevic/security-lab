// ASN-05 TIM 13
using Platform.Assignments.Application;
using Platform.Assignments.Contracts;
using Platform.Assignments.Domain.Enums;
using Platform.Assignments.Domain.Models;
using Platform.Assignments.Infrastructure;

namespace Platform.Tests.Assignments;

[TestFixture]
public sealed class AssignmentLookupServiceTests
{
    private const string Course = "course-oib";
    private const string GroupA = "group-a";
    private const string GroupB = "group-b";

    private const string StudentA = "student-a";       // enrolled, member of group-a
    private const string StudentB = "student-b";       // enrolled, member of group-b
    private const string NoGroup = "student-no-group"; // enrolled, in no group
    private const string Outsider = "student-outside"; // not enrolled

    private static readonly DateTimeOffset Due = new(2026, 12, 1, 23, 59, 59, TimeSpan.Zero);

    [Test]
    public async Task GetVisibleById_GroupMember_GetsGroupAssignment()
    {
        var assignment = GroupAssignment(GroupA);
        var fixture = new Fixture(assignment);

        var result = await fixture.Service.GetVisibleByIdAsync(assignment.Id, StudentA);

        Assert.That(result, Is.SameAs(assignment));
        Assert.That(fixture.Log.Entries, Is.Empty);
    }

    [Test]
    public async Task GetVisibleById_EnrolledStudent_GetsCourseAssignmentWithoutGroupCheck()
    {
        var assignment = CourseAssignment();
        var fixture = new Fixture(assignment) { Groups = new ThrowingGroupMembership() };

        var result = await fixture.Service.GetVisibleByIdAsync(assignment.Id, NoGroup);

        Assert.That(result, Is.SameAs(assignment));
    }

    [TestCase(StudentB, AssignmentGroupCodes.NotGroupMember)]
    [TestCase(NoGroup, AssignmentGroupCodes.NotGroupMember)]
    [TestCase(Outsider, AssignmentGroupCodes.NotEnrolled)]
    public async Task GetVisibleById_WhenStudentMayNotSee_ReturnsNullAndLogsReason(
        string studentId,
        string expectedCode)
    {
        var assignment = GroupAssignment(GroupA);
        var fixture = new Fixture(assignment);

        var result = await fixture.Service.GetVisibleByIdAsync(assignment.Id, studentId);

        Assert.That(result, Is.Null);
        Assert.That(fixture.Log.Entries, Is.EqualTo(new[] { (studentId, assignment.Id, expectedCode) }));
    }

    [Test]
    public async Task GetVisibleById_MissingAndHiddenAssignment_GiveTheSameAnswer()
    {
        var assignment = GroupAssignment(GroupA);
        var fixture = new Fixture(assignment);

        var hidden = await fixture.Service.GetVisibleByIdAsync(assignment.Id, StudentB);
        var missing = await fixture.Service.GetVisibleByIdAsync(Guid.NewGuid(), StudentB);

        Assert.That(hidden, Is.Null);
        Assert.That(missing, Is.Null);
    }

    [Test]
    public async Task GetVisibleById_AfterMembershipIsRemoved_ReturnsNull()
    {
        var assignment = GroupAssignment(GroupA);
        var fixture = new Fixture(assignment);
        Assert.That(await fixture.Service.GetVisibleByIdAsync(assignment.Id, StudentA), Is.Not.Null);

        fixture.Memberships.Remove(Course, GroupA, StudentA);

        Assert.That(await fixture.Service.GetVisibleByIdAsync(assignment.Id, StudentA), Is.Null);
    }

    [TestCase("")]
    [TestCase("student a")]
    [TestCase("student-a\n")]
    public async Task GetVisibleById_WithInvalidStudentId_ReturnsNullWithoutReading(string studentId)
    {
        var assignment = CourseAssignment();
        var fixture = new Fixture(assignment);

        var result = await fixture.Service.GetVisibleByIdAsync(assignment.Id, studentId);

        Assert.That(result, Is.Null);
        Assert.That(fixture.Repository.Calls, Is.Zero);
    }

    [Test]
    public async Task GetVisibleById_WithEmptyAssignmentId_ReturnsNullWithoutReading()
    {
        var fixture = new Fixture(CourseAssignment());

        var result = await fixture.Service.GetVisibleByIdAsync(Guid.Empty, StudentA);

        Assert.That(result, Is.Null);
        Assert.That(fixture.Repository.Calls, Is.Zero);
    }

    [Test]
    public async Task GetVisibleById_WhenRepositoryReturnsAnotherAssignment_ReturnsNull()
    {
        var fixture = new Fixture(CourseAssignment()) { IgnoreRequestedId = true };

        var result = await fixture.Service.GetVisibleByIdAsync(Guid.NewGuid(), StudentA);

        Assert.That(result, Is.Null);
    }

    [Test]
    public async Task GetVisibleById_WhenMembershipCheckFails_ReturnsNull()
    {
        var assignment = GroupAssignment(GroupA);
        var fixture = new Fixture(assignment) { Groups = new ThrowingGroupMembership() };

        var result = await fixture.Service.GetVisibleByIdAsync(assignment.Id, StudentA);

        Assert.That(result, Is.Null);
        Assert.That(fixture.Log.Entries.Single().Code, Is.EqualTo(VisibleAssignmentsService.CheckFailedCode));
    }

    [Test]
    public void GetVisibleById_WhenLogFails_ThrowsAndNeverReturnsTheAssignment()
    {
        var assignment = GroupAssignment(GroupA);
        var fixture = new Fixture(assignment);
        fixture.Log.Fails = true;

        Assert.ThrowsAsync<InvalidOperationException>(
            async () => await fixture.Service.GetVisibleByIdAsync(assignment.Id, StudentB));
    }

    [Test]
    public void GetVisibleById_WhenCancelled_Throws()
    {
        var assignment = GroupAssignment(GroupA);
        var fixture = new Fixture(assignment);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        Assert.ThrowsAsync(
            Is.InstanceOf<OperationCanceledException>(),
            async () => await fixture.Service.GetVisibleByIdAsync(assignment.Id, StudentA, cancelled.Token));
        Assert.That(fixture.Log.Entries, Is.Empty);
    }

    private static Assignment CourseAssignment() =>
        new(Guid.NewGuid(), Course, "revision-1", null, Due, 1, AssignmentScope.Course);

    private static Assignment GroupAssignment(string groupId) =>
        new(Guid.NewGuid(), Course, "revision-1", null, Due, 1, AssignmentScope.Group, groupId: groupId);

    private sealed class Fixture
    {
        public Fixture(Assignment assignment)
        {
            Repository = new FakeAssignmentRepository(assignment);
            Memberships.Add(Course, GroupA, StudentA);
            Memberships.Add(Course, GroupB, StudentB);
            Groups = Memberships;
        }

        public FakeAssignmentRepository Repository { get; }
        public InMemoryGroupMembership Memberships { get; } = new();
        public IGroupMembership Groups { get; init; }
        public RecordingVisibilityLog Log { get; } = new();

        public bool IgnoreRequestedId
        {
            init => Repository.IgnoreRequestedId = value;
        }

        public AssignmentLookupService Service => new(
            Repository,
            new FakeEnrollment(StudentA, StudentB, NoGroup),
            Groups,
            Log);
    }

    private sealed class FakeAssignmentRepository(Assignment assignment) : IAssignmentRepository
    {
        public int Calls { get; private set; }

        public bool IgnoreRequestedId { get; set; }

        public ValueTask<Assignment?> GetByIdAsync(Guid assignmentId, CancellationToken cancellationToken = default)
        {
            Calls++;
            return ValueTask.FromResult(
                IgnoreRequestedId || assignment.Id == assignmentId ? assignment : null);
        }

        public ValueTask<IReadOnlyList<Assignment>> GetForCoursesAsync(
            IReadOnlyCollection<string> courseIds,
            CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public ValueTask AddAsync(Assignment added, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public ValueTask UpdateAsync(Assignment updated, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
    }

    private sealed class FakeEnrollment(params string[] students) : ICourseEnrollmentCheck
    {
        public ValueTask<bool> IsActiveStudentAsync(
            string studentId,
            string courseId,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(courseId == Course && students.Contains(studentId));
        }
    }

    private sealed class ThrowingGroupMembership : IGroupMembership
    {
        public ValueTask<bool> IsGroupMemberAsync(
            string studentId,
            string courseId,
            string groupId,
            CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("membership store unavailable");
    }

    private sealed class RecordingVisibilityLog : IAssignmentVisibilityLog
    {
        public bool Fails { get; set; }

        public List<(string StudentId, Guid AssignmentId, string Code)> Entries { get; } = new();

        public ValueTask RecordHiddenAsync(
            string studentId,
            Guid assignmentId,
            string reasonCode,
            CancellationToken cancellationToken = default)
        {
            if (Fails)
            {
                throw new InvalidOperationException("log unavailable");
            }

            Entries.Add((studentId, assignmentId, reasonCode));
            return ValueTask.CompletedTask;
        }
    }
}
