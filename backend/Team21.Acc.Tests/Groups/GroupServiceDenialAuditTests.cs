using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Team21.Acc.Core.Common;
using Team21.Acc.Core.Groups;
using Team21.Acc.Core.Groups.Interfaces;
using Team21.Acc.Core.Groups.Visibility;
using Team21.Acc.Core.Groups.Visibility.Interfaces;
using Team21.Acc.Core.Interfaces;
using Team21.Acc.Infrastructure.Groups.Data;
using Team21.Acc.Infrastructure.Groups.Services;

namespace Team21.Acc.Tests.Groups;

/// <summary>
/// Central denial audit of group mutations (Denied Audit, case D9) through the real
/// <see cref="GroupService"/> and <see cref="GroupsDbContext"/> on SQLite in memory.
/// <para>
/// Contract: Member 1's <see cref="IGroupDenialAudit"/> (Acc06DenialAudit in Platform.Api) and Team 12's
/// mapping in issue #321 (comment 7357193135). A central access.denied is recorded only for a confirmed
/// denial after central Access allowed the request: a successful lookup returned the caller's active
/// membership in exactly this course, and the role is Student or Assistant. The record carries that verified
/// course ID (Member 1 mapping), never the group ID used by the local record. Every other unsuccessful answer (missing membership, which the current reader
/// also returns when its source fails, BL-M1-04; inactive account; technical failure; validation;
/// business rules) records nothing centrally. The answer is the same 404 either way, and a lost central
/// record never changes it. The local IAuditTrail record is kept unchanged.
/// </para>
/// <para>
/// The mutation endpoints reach the service only after central Access allowed the request
/// (ActiveAccountPolicy); here the service is called directly, as that endpoint would.
/// </para>
/// </summary>
public class GroupServiceDenialAuditTests
{
    public enum Mutation { Create, Add, Remove }

    public enum Caller { Student, Assistant, ReviewingAssistant }

    private Guid _courseId;
    private Guid _teacher;
    private Guid _student;
    private Group _group = null!;

    private SqliteGroupsDatabase _sqlite = null!;
    private AccountStatuses _accounts = null!;
    private CourseMemberships _courseMembers = null!;
    private CourseStates _courseStates = null!;
    private RecordingAuditTrail _audit = null!;
    private RecordingGroupMutationAudit _mutations = null!;
    private RecordingGroupDenialAudit _denials = null!;
    private RecordingLogger _log = null!;

    [SetUp]
    public async Task ValidWorld()
    {
        _courseId = Guid.NewGuid();
        _teacher = Guid.NewGuid();
        _student = Guid.NewGuid();

        _sqlite = new SqliteGroupsDatabase();
        _accounts = new AccountStatuses();
        _courseMembers = new CourseMemberships();
        _courseStates = new CourseStates();
        _audit = new RecordingAuditTrail();
        _mutations = new RecordingGroupMutationAudit();
        _denials = new RecordingGroupDenialAudit();
        _log = new RecordingLogger();

        _courseStates.Set(_courseId, CourseState.Active);
        GivenMember(_teacher, CourseRole.Teacher);
        GivenMember(_student, CourseRole.Student);

        await using var db = NewDb();
        _group = new Group { CourseId = _courseId, Name = "Group A", Status = GroupStatus.Active, CreatedBy = _teacher };
        db.Groups.Add(_group);
        db.GroupMembers.Add(new GroupMember { GroupId = _group.Id, UserId = _student, CreatedBy = _teacher });
        await db.SaveChangesAsync();
    }

    [TearDown]
    public void TearDown() => _sqlite.Dispose();

    // DA01. D9: a student or an assistant of this course (also one with review rights) is confirmed not to
    // be the course teacher. Exactly one central denial with the matching action and the verified course
    // ID (never the group ID); the answer, the local record and the data stay as before.
    [Test]
    public async Task ConfirmedRoleDenial_RecordsOneCentralDenial(
        [Values] Mutation mutation, [Values] Caller caller)
    {
        var callerId = GivenCaller(caller);
        var before = await SnapshotAsync();

        var result = await RunAsync(mutation, callerId);

        AssertCourseNotFound(result);
        Assert.That(_denials.Records, Is.EqualTo(new[] { new GroupDenialRecord(ActionOf(mutation), _courseId) }));
        Assert.That(_denials.Records[0].VerifiedCourseId, Is.Not.EqualTo(_group.Id), "the course, not the group");
        Assert.That(_audit.Records, Is.EqualTo(new[] { new AuditRecord(OperationOf(mutation), ResourceOf(mutation), AuditOutcome.Denied) }));
        Assert.That(_mutations.Calls, Is.Zero, "a denial never records a successful mutation");
        Assert.That(await SnapshotAsync(), Is.EqualTo(before));
    }

    // DA02. A central record that was not confirmed (the adapter answers Unavailable or Internal and never
    // throws) does not change the denial: same 404, same message, no exception detail, a safe warning.
    [Test]
    public async Task CentralRecordNotConfirmed_KeepsTheDenial(
        [Values] Mutation mutation, [Values(ErrorType.Unavailable, ErrorType.Internal)] ErrorType failure)
    {
        var callerId = GivenCaller(Caller.Student);
        _denials.Answer = () => failure == ErrorType.Unavailable
            ? Error.Unavailable("The ACC-06 denial could not be recorded.")
            : Error.Internal("The ACC-06 denial could not be recorded.");
        var before = await SnapshotAsync();

        var result = await RunAsync(mutation, callerId);

        AssertCourseNotFound(result);
        Assert.That(_denials.Records, Has.Length.EqualTo(1));
        Assert.That(_audit.Records, Has.Count.EqualTo(1), "the local record is unchanged");
        Assert.That(await SnapshotAsync(), Is.EqualTo(before));
        Assert.That(_log.Entries, Has.Some.Matches<(LogLevel Level, string Message)>(e =>
            e.Level == LogLevel.Warning && e.Message.Contains("not recorded by central Audit") && e.Message.Contains(failure.ToString())));
    }

    // DA03. A missing membership proves nothing yet: the current reader also answers null when its source
    // fails (BL-M1-04). Outsider, teacher of another course: local record only, no central denial.
    [Test]
    public async Task MissingMembership_RecordsNoCentralDenial(
        [Values] Mutation mutation, [Values(false, true)] bool teacherOfAnotherCourse)
    {
        var callerId = Guid.NewGuid();
        _accounts.Set(callerId, AccountStatus.Active);
        if (teacherOfAnotherCourse)
            _courseMembers.Set(callerId, new CourseMembership(Guid.NewGuid(), CourseRole.Teacher, Active: true, CanReview: true));

        var result = await RunAsync(mutation, callerId);

        AssertCourseNotFound(result);
        Assert.That(_denials.Records, Is.Empty);
        Assert.That(_audit.Records, Has.Count.EqualTo(1), "the local denial record is unchanged");
    }

    // DA04. D8: defensive checks of a membership that is not for this course or not active stay a 404
    // without a central denial (the real reader never returns such a membership).
    [Test]
    public async Task InconsistentMembership_RecordsNoCentralDenial(
        [Values] Mutation mutation, [Values(false, true)] bool inactive)
    {
        var callerId = Guid.NewGuid();
        _accounts.Set(callerId, AccountStatus.Active);
        _courseMembers.SetFor(callerId, _courseId, inactive
            ? new CourseMembership(_courseId, CourseRole.Student, Active: false, CanReview: false)
            : new CourseMembership(Guid.NewGuid(), CourseRole.Student, Active: true, CanReview: false));

        var result = await RunAsync(mutation, callerId);

        AssertCourseNotFound(result);
        Assert.That(_denials.Records, Is.Empty);
    }

    // DA05. D5: an account that is not active (central Access denies and records it first) records nothing
    // centrally in the service, even when a student membership exists.
    [Test]
    public async Task AccountNotActive_RecordsNoCentralDenial(
        [Values] Mutation mutation, [Values(AccountStatus.Blocked, AccountStatus.Inactive)] AccountStatus status)
    {
        var callerId = GivenCaller(Caller.Student);
        _accounts.Set(callerId, status);

        var result = await RunAsync(mutation, callerId);

        AssertCourseNotFound(result);
        Assert.That(_denials.Records, Is.Empty);
    }

    // DA06. A technical failure of the membership or account reader is Unavailable (503), never a denial.
    [Test]
    public async Task TechnicalFailure_RecordsNoDenial(
        [Values] Mutation mutation, [Values(false, true)] bool membershipReader)
    {
        var callerId = GivenCaller(Caller.Student);
        if (membershipReader)
            _courseMembers.Failure = () => new TimeoutException("membership source timed out");
        else
            _accounts.Failure = () => new TimeoutException("account source timed out");

        var result = await RunAsync(mutation, callerId);

        Assert.That(result.IsSuccess, Is.False);
        Assert.That(result.Error!.Type, Is.EqualTo(ErrorType.Unavailable));
        Assert.That(result.Error.Message, Does.Not.Contain("timed out"));
        Assert.That(_denials.Records, Is.Empty);
        Assert.That(_audit.Records, Is.Empty);
    }

    // DA07. Anonymous and invalid input are no authorization denials.
    [Test]
    public async Task AnonymousOrInvalidCourse_RecordsNoDenial([Values] Mutation mutation, [Values(false, true)] bool anonymous)
    {
        var result = anonymous
            ? await RunAsync(mutation, null)
            : await RunAsync(mutation, _teacher, Guid.Empty);

        Assert.That(result.Error!.Type, Is.EqualTo(anonymous ? ErrorType.Unauthorized : ErrorType.Validation));
        Assert.That(_denials.Records, Is.Empty);
        Assert.That(_audit.Records, Is.Empty);
    }

    // DA08. The teacher's business failures (archived group, duplicate, missing member) are no
    // authorization denials, and successful changes record no denial at all.
    [Test]
    public async Task TeacherOutcomes_RecordNoDenial()
    {
        await using (var db = NewDb())
        {
            Assert.That((await Service(_teacher, db).CreateGroupAsync(_courseId, "Group B")).IsSuccess, Is.True);
        }
        await using (var db = NewDb())
        {
            Assert.That((await Service(_teacher, db).CreateGroupAsync(_courseId, "Group A")).Error!.Type, Is.EqualTo(ErrorType.Conflict));
        }
        var other = Guid.NewGuid();
        GivenMember(other, CourseRole.Student);
        await using (var db = NewDb())
        {
            Assert.That((await Service(_teacher, db).AddMemberAsync(_courseId, _group.Id, other)).IsSuccess, Is.True);
        }
        await using (var db = NewDb())
        {
            Assert.That((await Service(_teacher, db).RemoveMemberAsync(_courseId, _group.Id, Guid.NewGuid())).Error!.Type, Is.EqualTo(ErrorType.NotFound));
        }
        await using (var db = NewDb())
        {
            Assert.That((await Service(_teacher, db).RemoveMemberAsync(_courseId, _group.Id, other)).IsSuccess, Is.True);
        }
        _courseStates.Set(_courseId, CourseState.Archived);
        await using (var db = NewDb())
        {
            Assert.That((await Service(_teacher, db).CreateGroupAsync(_courseId, "Group C")).Error!.Type, Is.EqualTo(ErrorType.Conflict));
        }

        Assert.That(_mutations.Records, Has.Length.EqualTo(3), "three confirmed successful mutations");
        Assert.That(_denials.Records, Is.Empty);
        Assert.That(_audit.Records, Is.Empty);
    }

    // DA09. Reads keep their answer and are never centrally audited as denials (group.read is not mapped).
    [Test]
    public async Task StudentReads_RecordNoDenial()
    {
        await using var db = NewDb();
        var service = Service(_student, db);

        Assert.That((await service.GetGroupsAsync(_courseId)).Error!.Type, Is.EqualTo(ErrorType.NotFound));
        Assert.That((await service.GetGroupAsync(_courseId, _group.Id)).Error!.Type, Is.EqualTo(ErrorType.NotFound));
        Assert.That((await service.GetMembersAsync(_courseId, _group.Id)).Error!.Type, Is.EqualTo(ErrorType.NotFound));
        Assert.That(_denials.Records, Is.Empty);
        Assert.That(_audit.Records, Is.Empty);
    }

    private Guid GivenCaller(Caller caller)
    {
        var callerId = Guid.NewGuid();
        _accounts.Set(callerId, AccountStatus.Active);
        _courseMembers.Set(callerId, caller switch
        {
            Caller.Student => new CourseMembership(_courseId, CourseRole.Student, Active: true, CanReview: false),
            Caller.Assistant => new CourseMembership(_courseId, CourseRole.Assistant, Active: true, CanReview: false),
            _ => new CourseMembership(_courseId, CourseRole.Assistant, Active: true, CanReview: true)
        });
        return callerId;
    }

    private void GivenMember(Guid userId, CourseRole role)
    {
        _accounts.Set(userId, AccountStatus.Active);
        _courseMembers.Set(userId, new CourseMembership(_courseId, role, Active: true, CanReview: role == CourseRole.Teacher));
    }

    private async Task<Result> RunAsync(Mutation mutation, Guid? callerId, Guid? courseId = null)
    {
        var course = courseId ?? _courseId;
        await using var db = NewDb();
        var service = Service(callerId, db);
        return mutation switch
        {
            Mutation.Create => Plain(await service.CreateGroupAsync(course, "Hijacked")),
            Mutation.Add => Plain(await service.AddMemberAsync(course, _group.Id, Guid.NewGuid())),
            _ => await service.RemoveMemberAsync(course, _group.Id, _student)
        };
    }

    private static Result Plain<T>(Result<T> result) => result.IsSuccess ? Result.Success() : result.Error!;

    private static GroupDenialAction ActionOf(Mutation mutation) => mutation switch
    {
        Mutation.Create => GroupDenialAction.Create,
        Mutation.Add => GroupDenialAction.AddMember,
        _ => GroupDenialAction.RemoveMember
    };

    private static string OperationOf(Mutation mutation) => mutation switch
    {
        Mutation.Create => "group.create",
        Mutation.Add => "group.member.add",
        _ => "group.member.remove"
    };

    private Guid ResourceOf(Mutation mutation) => mutation == Mutation.Create ? _courseId : _group.Id;

    private static void AssertCourseNotFound(Result result)
    {
        Assert.That(result.IsSuccess, Is.False);
        Assert.That(result.Error!.Type, Is.EqualTo(ErrorType.NotFound));
        Assert.That(result.Error.Message, Is.EqualTo("Course not found."));
    }

    private async Task<string> SnapshotAsync()
    {
        await using var db = NewDb();
        var groups = await db.Groups.IgnoreQueryFilters().AsNoTracking().OrderBy(g => g.Id)
            .Select(g => $"{g.Id}:{g.Name}:{g.Status}").ToListAsync();
        var members = await db.GroupMembers.IgnoreQueryFilters().AsNoTracking().OrderBy(m => m.Id)
            .Select(m => $"{m.Id}:{m.UserId}:{m.IsDeleted}").ToListAsync();
        return string.Join("|", groups) + "#" + string.Join("|", members);
    }

    private GroupsDbContext NewDb() => new(_sqlite.Options);

    private GroupService Service(Guid? callerId, GroupsDbContext db) =>
        new(db, new StubCurrentActor(callerId), _courseMembers, _accounts, _courseStates, _mutations, _denials, _audit,
            new TestCorrelationContext("group-denial-audit"), _log);

    // Test doubles of the other modules' readers

    private sealed record AuditRecord(string Action, Guid ResourceId, AuditOutcome Outcome);

    private sealed class RecordingAuditTrail : IAuditTrail
    {
        public List<AuditRecord> Records { get; } = new();

        public Task RecordAsync(string action, Guid resourceId, AuditOutcome outcome, CancellationToken ct = default)
        {
            Records.Add(new AuditRecord(action, resourceId, outcome));
            return Task.CompletedTask;
        }
    }

    private sealed class StubCurrentActor(Guid? userId) : ICurrentActor
    {
        public Guid? UserId { get; } = userId;
        public bool IsAuthenticated => UserId is not null;
    }

    private sealed class AccountStatuses : IAccountStatusReader
    {
        private readonly Dictionary<Guid, AccountStatus> _statuses = new();

        public Func<Exception>? Failure { get; set; }

        public void Set(Guid accountId, AccountStatus status) => _statuses[accountId] = status;

        public Task<AccountStatus> GetStatusAsync(Guid accountId, CancellationToken ct = default) =>
            Failure is { } failure
                ? Task.FromException<AccountStatus>(failure())
                : Task.FromResult(_statuses.GetValueOrDefault(accountId, AccountStatus.Inactive));
    }

    private sealed class CourseMemberships : ICourseMembershipReader
    {
        private readonly Dictionary<(Guid, Guid), CourseMembership> _memberships = new();

        public Func<Exception>? Failure { get; set; }

        public void Set(Guid accountId, CourseMembership membership) =>
            _memberships[(accountId, membership.CourseId)] = membership;

        // Answers the lookup of one course with any membership, to model an inconsistent reader
        public void SetFor(Guid accountId, Guid courseId, CourseMembership membership) =>
            _memberships[(accountId, courseId)] = membership;

        public Task<CourseMembership?> FindAsync(Guid accountId, Guid courseId, CancellationToken ct = default) =>
            Failure is { } failure
                ? Task.FromException<CourseMembership?>(failure())
                : Task.FromResult(_memberships.GetValueOrDefault((accountId, courseId)));
    }

    private sealed class CourseStates : ICourseStateReader
    {
        private readonly Dictionary<Guid, CourseState> _states = new();

        public void Set(Guid courseId, CourseState state) => _states[courseId] = state;

        public Task<CourseState?> GetStateAsync(Guid courseId, CancellationToken ct = default) =>
            Task.FromResult(_states.TryGetValue(courseId, out var state) ? state : (CourseState?)null);
    }

    private sealed class RecordingLogger : ILogger<GroupService>
    {
        private readonly Lock _gate = new();
        private readonly List<(LogLevel Level, string Message)> _entries = [];

        public (LogLevel Level, string Message)[] Entries { get { lock (_gate) return [.. _entries]; } }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            lock (_gate)
                _entries.Add((logLevel, formatter(state, exception)));
        }
    }
}
