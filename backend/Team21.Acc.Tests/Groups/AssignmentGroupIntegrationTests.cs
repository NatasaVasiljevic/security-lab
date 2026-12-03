using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.EntityFrameworkCore;
using Platform.Assignments.Application;
using Platform.Assignments.Contracts;
using Platform.Assignments.Domain.Enums;
using Platform.Assignments.Domain.Models;
using Team21.Acc.Api.Groups;
using Team21.Acc.Core.Common;
using Team21.Acc.Core.Groups;
using Team21.Acc.Core.Groups.Visibility;
using Team21.Acc.Core.Groups.Visibility.Interfaces;
using Team21.Acc.Core.Interfaces;
using Team21.Acc.Infrastructure.Groups.Data;
using Team21.Acc.Infrastructure.Groups.Services;

namespace Team21.Acc.Tests.Groups;

/// <summary>
/// ASN-05 / ACC-06 integration (M2-09): Team 13's real VisibleAssignmentsService and
/// StartAttemptService with ACC-06's real AssignmentGroupMembershipAdapter and GroupMembershipReader.
/// Removals go through the real GroupService.
/// <para>
/// Real: the two ASN services and AssignmentGroupPolicy, the ACC-06 adapter, reader and GroupService.
/// Database: the groups schema on EF in memory, and in the PostgreSql fixture on a disposable
/// PostgreSQL database built by the real migrations.
/// Test doubles (ASN has no implementation of these on our branch or origin/main): assignment
/// repository, attempt store, enrollment check, start authorization and visibility log; on the ACC-06
/// side, the account status, course membership, course state and audit inputs of GroupService.
/// Not covered: HTTP hosting of ASN (Platform.Api does not reference Platform.Assignments) and LAB
/// content delivery. LAB decides content access per course; whether it must also follow an
/// assignment's group needs an agreed assignment-content visibility contract (open handoff).
/// </para>
/// </summary>
[TestFixture(false)]
[TestFixture(true, Category = "PostgreSql")]
public class AssignmentGroupIntegrationTests(bool postgres)
{
    private DisposableGroupsDatabases? _databases;
    private DbContextOptions<GroupsDbContext> _options = null!;
    private World _world = null!;
    private SqliteGroupsDatabase? _sqlite;

    [SetUp]
    public async Task SetUp()
    {
        if (postgres)
        {
            if (DisposableGroupsDatabases.ServerConnectionString is not { } server)
            {
                Assert.Ignore($"Set {DisposableGroupsDatabases.ConnectionVariable} to a dedicated PostgreSQL test server.");
                return;
            }
            _databases = new DisposableGroupsDatabases(server);
        }

        try
        {
            // Removals go through GroupService, whose mutations need a real transaction (BL-SH-01)
            _options = _databases is not null
                ? await _databases.CreateAsync()
                : (_sqlite = new SqliteGroupsDatabase()).Options;
            _world = new World();
            await _world.SeedAsync(_options);
        }
        catch
        {
            await TearDown(); // NUnit skips TearDown when SetUp fails
            throw;
        }
    }

    [TearDown]
    public async Task TearDown()
    {
        _sqlite?.Dispose();
        _sqlite = null;
        if (_databases is not null)
        {
            await _databases.DisposeAsync();
            _databases = null;
        }
    }

    // IN01. ASN-05 / ACC-06 positive: a group A student sees and starts the group A assignment.
    [Test]
    public async Task GroupAStudent_SeesAndStartsGroupAAssignment()
    {
        var visible = await VisibleToAsync(_world.StudentA);

        Assert.That(visible, Is.EquivalentTo(new[] { _world.GroupAAssignment.Id, _world.CourseWideAssignment.Id }));
        var attempt = await StartAsync(_world.GroupAAssignment, _world.StudentA);
        Assert.That(attempt, Is.Not.EqualTo(Guid.Empty));
        Assert.That(_world.Attempts.Started, Is.EqualTo(new[] { (_world.GroupAAssignment.Id, Id(_world.StudentA)) }));
    }

    // IN02. ACC-06: members of one group do not get another group's assignment, in the list or by id.
    [Test]
    public async Task GroupBStudent_CannotSeeOrStartGroupAAssignment()
    {
        var visible = await VisibleToAsync(_world.StudentB);

        Assert.That(visible, Is.EquivalentTo(new[] { _world.GroupBAssignment.Id, _world.CourseWideAssignment.Id }));
        AssertDenied(() => StartAsync(_world.GroupAAssignment, _world.StudentB));
        Assert.That(_world.Attempts.Started, Is.Empty, "a denied start creates no attempt");
        Assert.That(_world.HiddenLog, Does.Contain((Id(_world.StudentB), _world.GroupAAssignment.Id)));
    }

    // IN03. ASN-05: a course-wide assignment stays open to an enrolled student without any group, and
    // closed to an account that is not enrolled (ASN's own enrollment check).
    [Test]
    public async Task CourseWideAssignment_OpenToEnrolledStudentOnly()
    {
        Assert.That(await VisibleToAsync(_world.StudentWithoutGroup), Is.EqualTo(new[] { _world.CourseWideAssignment.Id }));
        Assert.That(await StartAsync(_world.CourseWideAssignment, _world.StudentWithoutGroup), Is.Not.EqualTo(Guid.Empty));

        Assert.That(await VisibleToAsync(_world.Outsider), Is.Empty);
        AssertDenied(() => StartAsync(_world.CourseWideAssignment, _world.Outsider));
        Assert.That(_world.Attempts.Started.Select(a => a.Student), Is.All.EqualTo(Id(_world.StudentWithoutGroup)));
    }

    // IN04. SEC-01 cross-course: the assignment of course A names a group of course B in which the student
    // really is a member. That membership never counts for course A.
    [Test]
    public async Task MembershipInAnotherCoursesGroup_DoesNotGrantAssignment()
    {
        var visible = await VisibleToAsync(_world.StudentA);

        Assert.That(visible, Does.Not.Contain(_world.ForeignGroupAssignment.Id));
        AssertDenied(() => StartAsync(_world.ForeignGroupAssignment, _world.StudentA));
        Assert.That(_world.Attempts.Started, Is.Empty);
    }

    // IN05. ACC-06, 2.1: removal through GroupService revokes the assignment on the very next request;
    // the attempt made before removal stays and no new one is created.
    [Test]
    public async Task RemovingMembership_RevokesVisibilityAndStartImmediately()
    {
        Assert.That(await VisibleToAsync(_world.StudentA), Does.Contain(_world.GroupAAssignment.Id));
        await StartAsync(_world.GroupAAssignment, _world.StudentA);

        await using (var db = new GroupsDbContext(_options))
        {
            var removal = await _world.Groups(db).RemoveMemberAsync(_world.CourseA, _world.GroupA, _world.StudentA);
            Assert.That(removal.IsSuccess, Is.True);
        }

        Assert.That(await VisibleToAsync(_world.StudentA), Does.Not.Contain(_world.GroupAAssignment.Id));
        AssertDenied(() => StartAsync(_world.GroupAAssignment, _world.StudentA));
        Assert.That(_world.Attempts.Started, Has.Count.EqualTo(1), "only the attempt made before the removal");
    }

    // IN06. ACC-05 fail closed: when the membership lookup fails, the group assignment is hidden and cannot
    // be started; a course-wide assignment does not depend on it and stays visible.
    [Test]
    public async Task MembershipLookupFailure_DeniesGroupAssignment()
    {
        var failing = new AssignmentGroupMembershipAdapter(new FailingReader());

        var visible = await VisibleToAsync(_world.StudentA, failing);

        Assert.That(visible, Is.EqualTo(new[] { _world.CourseWideAssignment.Id }));
        Assert.That(_world.HiddenLog, Does.Contain((Id(_world.StudentA), _world.GroupAAssignment.Id)));
        AssertDenied(() => StartAsync(_world.GroupAAssignment, _world.StudentA, failing));
        Assert.That(_world.Attempts.Started, Is.Empty);
    }

    // IN07. ASN-05 id contract (lower-case "D" GUIDs): an assignment whose GroupId is not an ACC-06 GUID
    // (for example ASN's own test style "group-a") never matches a membership; it fails closed.
    [Test]
    public async Task NonGuidGroupId_FailsClosed()
    {
        var legacy = _world.AddAssignment(AssignmentScope.Group, "group-a");

        Assert.That(await VisibleToAsync(_world.StudentA), Does.Not.Contain(legacy.Id));
        AssertDenied(() => StartAsync(legacy, _world.StudentA));
        Assert.That(_world.Attempts.Started, Is.Empty);
    }

    // IN08. Cancellation reaches the ACC-06 adapter through both ASN services and is not turned into a
    // denial or an answer; a cancelled start creates no attempt.
    [Test]
    public void Cancellation_PropagatesThroughAsnServicesAndCreatesNoAttempt()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        Assert.ThrowsAsync(Is.InstanceOf<OperationCanceledException>(),
            () => VisibleToAsync(_world.StudentA, ct: cancelled.Token));
        Assert.ThrowsAsync(Is.InstanceOf<OperationCanceledException>(),
            () => StartAsync(_world.GroupAAssignment, _world.StudentA, ct: cancelled.Token));
        Assert.That(_world.Attempts.Started, Is.Empty);
        Assert.That(_world.HiddenLog, Is.Empty, "a cancelled check is not recorded as a denial");
    }

    // IN09. ASN-05 direct access by id (AssignmentLookupService) follows the same ACC-06 answer as the
    // list: group A's assignment opens for StudentA, is the same "not found" (null) for StudentB, for an
    // outsider and when the membership lookup fails, and closes for StudentA on the next request after
    // the removal.
    [Test]
    public async Task DirectAccessById_FollowsGroupMembership()
    {
        Assert.That(await LookupAsync(_world.GroupAAssignment, _world.StudentA), Is.EqualTo(_world.GroupAAssignment.Id));
        Assert.That(await LookupAsync(_world.GroupAAssignment, _world.StudentB), Is.Null);
        Assert.That(await LookupAsync(_world.GroupAAssignment, _world.Outsider), Is.Null);
        Assert.That(await LookupAsync(_world.GroupAAssignment, _world.StudentA,
            new AssignmentGroupMembershipAdapter(new FailingReader())), Is.Null, "a failed lookup never opens it");

        await using (var db = new GroupsDbContext(_options))
        {
            var removal = await _world.Groups(db).RemoveMemberAsync(_world.CourseA, _world.GroupA, _world.StudentA);
            Assert.That(removal.IsSuccess, Is.True);
        }

        Assert.That(await LookupAsync(_world.GroupAAssignment, _world.StudentA), Is.Null);
        Assert.That(await LookupAsync(_world.CourseWideAssignment, _world.StudentA), Is.EqualTo(_world.CourseWideAssignment.Id));
    }

    // Each call is one request: a fresh context, as the scoped reader would get
    private async Task<Guid[]> VisibleToAsync(Guid student, IGroupMembership? membership = null, CancellationToken ct = default)
    {
        await using var db = new GroupsDbContext(_options);
        var service = new VisibleAssignmentsService(
            _world.Assignments, _world.Enrollment, membership ?? Adapter(db), _world.VisibilityLog);
        var visible = await service.GetVisibleForStudentAsync(Id(student), [Id(_world.CourseA)], ct);
        return visible.Select(a => a.Id).ToArray();
    }

    private async Task<Guid> StartAsync(
        Assignment assignment, Guid student, IGroupMembership? membership = null, CancellationToken ct = default)
    {
        await using var db = new GroupsDbContext(_options);
        var service = new StartAttemptService(
            _world.Assignments, _world.Attempts, _world.Enrollment, membership ?? Adapter(db));
        return await service.StartAttemptAsync(assignment.Id, Id(student), Guid.NewGuid(), ct);
    }

    private async Task<Guid?> LookupAsync(Assignment assignment, Guid student, IGroupMembership? membership = null)
    {
        await using var db = new GroupsDbContext(_options);
        var service = new AssignmentLookupService(
            _world.Assignments, _world.Enrollment, membership ?? Adapter(db), _world.VisibilityLog);
        return (await service.GetVisibleByIdAsync(assignment.Id, Id(student)))?.Id;
    }

    private static AssignmentGroupMembershipAdapter Adapter(GroupsDbContext db) => new(new GroupMembershipReader(db));

    private static void AssertDenied(AsyncTestDelegate start)
    {
        var error = Assert.ThrowsAsync<UnauthorizedAccessException>(start);
        Assert.That(error!.Message, Is.EqualTo("Access denied."), "same answer for every denial");
    }

    private static string Id(Guid id) => id.ToString("D");

    private sealed class FailingReader : IGroupMembershipReader
    {
        public Task<IReadOnlyList<GroupMembership>> GroupsOfAsync(Guid accountId, Guid courseId, CancellationToken ct = default) =>
            throw new InvalidOperationException("membership store unavailable");
    }

    /// <summary>
    /// Course A: group A (StudentA), group B (StudentB); StudentWithoutGroup is enrolled in no group.
    /// Course B: a group with StudentA as member. Assignments in course A: one for group A, one for
    /// group B, one course-wide and one naming course B's group. The outsider is enrolled nowhere.
    /// </summary>
    private sealed class World :
        ICourseEnrollmentCheck, IStartAttemptAuthorization, IAssignmentVisibilityLog,
        IAccountStatusReader, ICourseMembershipReader, ICourseStateReader, IAuditTrail
    {
        private readonly HashSet<(string Student, string Course)> _enrolled = [];

        public Guid Teacher { get; } = Guid.NewGuid();
        public Guid StudentA { get; } = Guid.NewGuid();
        public Guid StudentB { get; } = Guid.NewGuid();
        public Guid StudentWithoutGroup { get; } = Guid.NewGuid();
        public Guid Outsider { get; } = Guid.NewGuid();
        public Guid CourseA { get; } = Guid.NewGuid();
        public Guid CourseB { get; } = Guid.NewGuid();
        public Guid GroupA { get; } = Guid.NewGuid();
        public Guid GroupB { get; } = Guid.NewGuid();
        public Guid ForeignGroup { get; } = Guid.NewGuid();

        public AssignmentStore Assignments { get; } = new();
        public AttemptStore Attempts { get; } = new();
        public World Enrollment => this;
        public World VisibilityLog => this;
        public List<(string Student, Guid Assignment)> HiddenLog { get; } = [];

        public Assignment GroupAAssignment { get; private set; } = null!;
        public Assignment GroupBAssignment { get; private set; } = null!;
        public Assignment CourseWideAssignment { get; private set; } = null!;
        public Assignment ForeignGroupAssignment { get; private set; } = null!;

        public async Task SeedAsync(DbContextOptions<GroupsDbContext> options)
        {
            foreach (var student in new[] { StudentA, StudentB, StudentWithoutGroup })
                _enrolled.Add((Id(student), Id(CourseA)));
            _enrolled.Add((Id(StudentA), Id(CourseB)));

            await using (var db = new GroupsDbContext(options))
            {
                db.Groups.AddRange(
                    new Group { Id = GroupA, CourseId = CourseA, Name = "Group A", CreatedBy = Teacher },
                    new Group { Id = GroupB, CourseId = CourseA, Name = "Group B", CreatedBy = Teacher },
                    new Group { Id = ForeignGroup, CourseId = CourseB, Name = "Foreign group", CreatedBy = Teacher });
                db.GroupMembers.AddRange(
                    new GroupMember { GroupId = GroupA, UserId = StudentA, CreatedBy = Teacher },
                    new GroupMember { GroupId = GroupB, UserId = StudentB, CreatedBy = Teacher },
                    new GroupMember { GroupId = ForeignGroup, UserId = StudentA, CreatedBy = Teacher });
                await db.SaveChangesAsync();
            }

            GroupAAssignment = AddAssignment(AssignmentScope.Group, Id(GroupA));
            GroupBAssignment = AddAssignment(AssignmentScope.Group, Id(GroupB));
            CourseWideAssignment = AddAssignment(AssignmentScope.Course, null);
            ForeignGroupAssignment = AddAssignment(AssignmentScope.Group, Id(ForeignGroup));
        }

        public Assignment AddAssignment(AssignmentScope scope, string? groupId)
        {
            var assignment = new Assignment(
                Guid.NewGuid(), Id(CourseA), $"revision-{Guid.NewGuid():N}",
                availableFromUtc: null, dueAtUtc: DateTimeOffset.UtcNow.AddDays(7), maxAttempts: 3,
                scope, groupId: groupId);
            Assignments.Add(assignment);
            return assignment;
        }

        public GroupService Groups(GroupsDbContext db) =>
            new(db, new Actor(Teacher), this, this, this, Mutations, Denials, this, new TestCorrelationContext(), NullLogger<GroupService>.Instance);

        public RecordingGroupMutationAudit Mutations { get; } = new();

        public RecordingGroupDenialAudit Denials { get; } = new();

        // ASN enrollment and start authorization (ACC-02/ASN inputs, doubles): active student of the course
        public ValueTask<bool> IsActiveStudentAsync(string studentId, string courseId, CancellationToken ct = default) =>
            ValueTask.FromResult(_enrolled.Contains((studentId, courseId)));

        public ValueTask<bool> CanStartAsync(string studentId, Guid assignmentId, string courseId, CancellationToken ct = default) =>
            ValueTask.FromResult(_enrolled.Contains((studentId, courseId)));

        public ValueTask RecordHiddenAsync(string studentId, Guid assignmentId, string reasonCode, CancellationToken ct = default)
        {
            HiddenLog.Add((studentId, assignmentId));
            return ValueTask.CompletedTask;
        }

        // GroupService inputs (doubles): the teacher is an active teacher of course A
        public Task<AccountStatus> GetStatusAsync(Guid accountId, CancellationToken ct = default) =>
            Task.FromResult(AccountStatus.Active);

        public Task<CourseMembership?> FindAsync(Guid accountId, Guid courseId, CancellationToken ct = default) =>
            Task.FromResult(accountId == Teacher && courseId == CourseA
                ? new CourseMembership(CourseA, CourseRole.Teacher, Active: true, CanReview: true)
                : null);

        public Task<CourseState?> GetStateAsync(Guid courseId, CancellationToken ct = default) =>
            Task.FromResult<CourseState?>(CourseState.Active);

        public Task RecordAsync(string action, Guid resourceId, AuditOutcome outcome, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class Actor(Guid userId) : ICurrentActor
    {
        public Guid? UserId { get; } = userId;
        public bool IsAuthenticated => true;
    }

    // ASN stores (doubles): no implementation exists on our branch or origin/main
    private sealed class AssignmentStore : IAssignmentRepository
    {
        private readonly List<Assignment> _assignments = [];

        public void Add(Assignment assignment) => _assignments.Add(assignment);

        public ValueTask<Assignment?> GetByIdAsync(Guid assignmentId, CancellationToken ct = default) =>
            ValueTask.FromResult(_assignments.SingleOrDefault(a => a.Id == assignmentId));

        public ValueTask<IReadOnlyList<Assignment>> GetForCoursesAsync(IReadOnlyCollection<string> courseIds, CancellationToken ct = default) =>
            ValueTask.FromResult<IReadOnlyList<Assignment>>(_assignments.Where(a => courseIds.Contains(a.CourseId)).ToList());

        public ValueTask AddAsync(Assignment assignment, CancellationToken ct = default) => throw new NotSupportedException();

        public ValueTask UpdateAsync(Assignment assignment, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class AttemptStore : IAttemptStore
    {
        public List<(Guid Assignment, string Student)> Started { get; } = [];

        public ValueTask<Guid?> TryStartAsync(
            Guid assignmentId, string studentId, string publishedLabRevisionId, int maxAttempts, Guid requestId,
            CancellationToken ct = default)
        {
            if (Started.Count(a => a.Assignment == assignmentId && a.Student == studentId) >= maxAttempts)
                return ValueTask.FromResult<Guid?>(null);

            Started.Add((assignmentId, studentId));
            return ValueTask.FromResult<Guid?>(Guid.NewGuid());
        }
    }
}
