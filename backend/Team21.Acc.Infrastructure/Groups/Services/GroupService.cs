using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;
using Team21.Acc.Core.Common;
using Team21.Acc.Core.Groups;
using Team21.Acc.Core.Groups.Dtos;
using Team21.Acc.Core.Groups.Interfaces;
using Team21.Acc.Core.Groups.Visibility;
using Team21.Acc.Core.Groups.Visibility.Interfaces;
using Team21.Acc.Core.Interfaces;
using Team21.Acc.Infrastructure.Groups.Data;

namespace Team21.Acc.Infrastructure.Groups.Services;

/// <summary>
/// Group management for the teacher of a course (ACC-06). Every denial answers 404 like a missing
/// course. Members are removed with a soft delete, so the history stays.
/// <para>
/// Dependency failures (BL-M2-01) are handled at each reader call, database query and save, and only
/// for supported technical failures (see <see cref="IsTechnicalFailure"/>). Such a failure ends the call
/// with Unavailable (503) and a fixed message, and only the exception type is logged. It is never an
/// allow, a denial, an empty list or a NotFound. Programming defects and the caller's own cancellation
/// keep propagating. A save that did not succeed leaves nothing tracked. When the database cannot say
/// whether a save was committed, the answer says the change could not be confirmed, never that nothing
/// was saved. A technical failure of the denial audit sink keeps the denial and logs the lost record.
/// The success audit after a save is unchanged: its failure is the open shared task BL-SH-01.
/// </para>
/// </summary>
public class GroupService : IGroupService
{
    private const string UnavailableMessage = "Group management is temporarily unavailable.";
    private const string UnconfirmedMessage = "The group change could not be confirmed.";

    // SQLSTATE classes in which the server reports that it cannot serve the request now: 08 connection,
    // 40 transaction rollback (serialization, deadlock), 53 insufficient resources, 57 operator
    // intervention (statement timeout, shutdown), 58 system error; plus 55P03 lock not available.
    // Every other server error (syntax, undefined object, privilege, data, integrity) is a defect in
    // code, data or configuration and propagates.
    private static readonly string[] UnavailableClasses = ["08", "40", "53", "57", "58"];

    private readonly IGroupsDbContext _context;
    private readonly ICurrentActor _actor;
    private readonly ICourseMembershipReader _membershipReader;
    private readonly IAccountStatusReader _accountStatusReader;
    private readonly ICourseStateReader _courseStates;
    private readonly IAuditTrail _audit;
    private readonly ICorrelationContext _correlation;
    private readonly ILogger<GroupService> _logger;

    public GroupService(
        IGroupsDbContext context,
        ICurrentActor actor,
        ICourseMembershipReader membershipReader,
        IAccountStatusReader accountStatusReader,
        ICourseStateReader courseStates,
        IAuditTrail audit,
        ICorrelationContext correlation,
        ILogger<GroupService> logger)
    {
        _context = context;
        _actor = actor;
        _membershipReader = membershipReader;
        _accountStatusReader = accountStatusReader;
        _courseStates = courseStates;
        _audit = audit;
        _correlation = correlation;
        _logger = logger;
    }

    public async Task<Result<GroupDto>> CreateGroupAsync(
        Guid courseId,
        string name,
        CancellationToken ct = default)
    {
        const string operation = "group.create";

        var accessError = await CheckTeacherAccessAsync(operation, courseId, ct);
        if (accessError is not null)
            return await DeniedAsync(operation, courseId, accessError, ct);

        if (string.IsNullOrWhiteSpace(name))
            return Error.Validation("Group name is required.");

        if (name != name.Trim())
            return Error.Validation("Group name cannot have leading or trailing whitespace.");

        if (name.Length > Group.NameMaxLength)
            return Error.Validation($"Group name cannot exceed {Group.NameMaxLength} characters.");

        if (name.Any(char.IsControl))
            return Error.Validation("Group name cannot contain control characters.");

        var courseError = await CheckCourseOpenAsync(operation, courseId, ct);
        if (courseError is not null)
            return courseError;

        var nameTaken = await ReadAsync(operation, "groups", () => _context.Groups
            .AnyAsync(g =>
                g.CourseId == courseId &&
                g.Status == GroupStatus.Active &&
                g.Name == name, ct), ct);
        if (nameTaken.IsFailure)
            return nameTaken.Error!;

        if (nameTaken.Value)
            return Error.Conflict("A group with this name already exists in the course.");

        var group = new Group
        {
            CourseId = courseId,
            Name = name,
            CreatedBy = _actor.UserId!.Value
        };

        _context.Groups.Add(group);

        var saveError = await SaveAsync(operation,
            ex => IsUniqueViolation(ex) ? Error.Conflict("A group with this name already exists in the course.") : null,
            ct);
        if (saveError is not null)
            return saveError;

        // The change is already saved, so a cancelled request must not lose its audit record
        await _audit.RecordAsync(operation, group.Id, AuditOutcome.Success, CancellationToken.None);

        return Result<GroupDto>.Success(ToDto(group.Id, group.CourseId, group.Name, group.Status));
    }

    public async Task<Result<IReadOnlyList<GroupDto>>> GetGroupsAsync(
        Guid courseId,
        CancellationToken ct = default)
    {
        const string operation = "group.list";

        var accessError = await CheckTeacherAccessAsync(operation, courseId, ct);
        if (accessError is not null)
            return accessError;

        var groups = await ReadAsync(operation, "groups", () => _context.Groups
            .AsNoTracking()
            .Where(g => g.CourseId == courseId)
            .OrderBy(g => g.Name)
            .Select(g => new { g.Id, g.CourseId, g.Name, g.Status })
            .ToListAsync(ct), ct);
        if (groups.IsFailure)
            return groups.Error!;

        return Result<IReadOnlyList<GroupDto>>.Success(
            groups.Value!.Select(g => ToDto(g.Id, g.CourseId, g.Name, g.Status)).ToList());
    }

    public async Task<Result<GroupDto>> GetGroupAsync(
        Guid courseId,
        Guid groupId,
        CancellationToken ct = default)
    {
        const string operation = "group.get";

        var accessError = await CheckTeacherAccessAsync(operation, courseId, ct);
        if (accessError is not null)
            return accessError;

        if (groupId == Guid.Empty)
            return Error.Validation("Invalid group ID.");

        var found = await ReadAsync(operation, "groups", () => _context.Groups
            .AsNoTracking()
            .Where(g => g.Id == groupId && g.CourseId == courseId)
            .Select(g => new { g.Id, g.CourseId, g.Name, g.Status })
            .FirstOrDefaultAsync(ct), ct);
        if (found.IsFailure)
            return found.Error!;

        if (found.Value is not { } group)
            return Error.NotFound("Group not found.");

        return Result<GroupDto>.Success(ToDto(group.Id, group.CourseId, group.Name, group.Status));
    }

    public async Task<Result<IReadOnlyList<GroupMemberDto>>> GetMembersAsync(
        Guid courseId,
        Guid groupId,
        CancellationToken ct = default)
    {
        const string operation = "group.member.list";

        var accessError = await CheckTeacherAccessAsync(operation, courseId, ct);
        if (accessError is not null)
            return accessError;

        if (groupId == Guid.Empty)
            return Error.Validation("Invalid group ID.");

        var groupExists = await ReadAsync(operation, "groups", () => _context.Groups
            .AnyAsync(g => g.Id == groupId && g.CourseId == courseId, ct), ct);
        if (groupExists.IsFailure)
            return groupExists.Error!;

        if (!groupExists.Value)
            return Error.NotFound("Group not found.");

        // Removed members are soft deleted and left out by the query filter
        var members = await ReadAsync(operation, "group-members", () => _context.GroupMembers
            .AsNoTracking()
            .Where(m => m.GroupId == groupId)
            .OrderBy(m => m.CreatedAt)
            .Select(m => new GroupMemberDto(m.Id, m.GroupId, m.UserId, m.CreatedAt))
            .ToListAsync(ct), ct);
        if (members.IsFailure)
            return members.Error!;

        return Result<IReadOnlyList<GroupMemberDto>>.Success(members.Value!);
    }

    public async Task<Result<GroupMemberDto>> AddMemberAsync(
        Guid courseId,
        Guid groupId,
        Guid userId,
        CancellationToken ct = default)
    {
        const string operation = "group.member.add";

        var accessError = await CheckTeacherAccessAsync(operation, courseId, ct);
        if (accessError is not null)
            return await DeniedAsync(operation, groupId, accessError, ct);

        if (groupId == Guid.Empty)
            return Error.Validation("Invalid group ID.");

        if (userId == Guid.Empty)
            return Error.Validation("Invalid user ID.");

        var found = await ReadAsync(operation, "groups", () => _context.Groups
            .AsNoTracking()
            .FirstOrDefaultAsync(g => g.Id == groupId && g.CourseId == courseId, ct), ct);
        if (found.IsFailure)
            return found.Error!;

        if (found.Value is not { } group)
            return Error.NotFound("Group not found.");

        if (group.Status != GroupStatus.Active)
            return Error.Conflict("Group is archived.");

        var courseError = await CheckCourseOpenAsync(operation, courseId, ct);
        if (courseError is not null)
            return courseError;

        // The course is checked too: a reader answer for another course must not let a student in
        var student = await ReadAsync(operation, "student-course-membership",
            () => _membershipReader.FindAsync(userId, courseId, ct), ct);
        if (student.IsFailure)
            return student.Error!;

        if (student.Value is not { } membership ||
            !membership.Active ||
            membership.CourseId != courseId ||
            membership.Role != CourseRole.Student)
        {
            return Error.Validation("User is not an active student in this course.");
        }

        var studentStatus = await ReadAsync(operation, "student-account-status",
            () => _accountStatusReader.GetStatusAsync(userId, ct), ct);
        if (studentStatus.IsFailure)
            return studentStatus.Error!;

        if (studentStatus.Value != AccountStatus.Active)
            return Error.Validation("Student account is not active.");

        var alreadyMember = await ReadAsync(operation, "group-members", () => _context.GroupMembers
            .AnyAsync(m => m.GroupId == groupId && m.UserId == userId, ct), ct);
        if (alreadyMember.IsFailure)
            return alreadyMember.Error!;

        if (alreadyMember.Value)
            return Error.Conflict("Student is already a member of this group.");

        var member = new GroupMember
        {
            GroupId = groupId,
            UserId = userId,
            CreatedBy = _actor.UserId!.Value
        };

        _context.GroupMembers.Add(member);

        var saveError = await SaveAsync(operation,
            ex => IsUniqueViolation(ex) ? Error.Conflict("Student is already a member of this group.") : null,
            ct);
        if (saveError is not null)
            return saveError;

        // The change is already saved, so a cancelled request must not lose its audit record
        await _audit.RecordAsync(operation, groupId, AuditOutcome.Success, CancellationToken.None);

        return Result<GroupMemberDto>.Success(
            new GroupMemberDto(member.Id, member.GroupId, member.UserId, member.CreatedAt));
    }

    public async Task<Result> RemoveMemberAsync(
        Guid courseId,
        Guid groupId,
        Guid userId,
        CancellationToken ct = default)
    {
        const string operation = "group.member.remove";

        var accessError = await CheckTeacherAccessAsync(operation, courseId, ct);
        if (accessError is not null)
            return await DeniedAsync(operation, groupId, accessError, ct);

        if (groupId == Guid.Empty)
            return Error.Validation("Invalid group ID.");

        if (userId == Guid.Empty)
            return Error.Validation("Invalid user ID.");

        var found = await ReadAsync(operation, "groups", () => _context.Groups
            .AsNoTracking()
            .FirstOrDefaultAsync(g => g.Id == groupId && g.CourseId == courseId, ct), ct);
        if (found.IsFailure)
            return found.Error!;

        if (found.Value is not { } group)
            return Error.NotFound("Group not found.");

        // Members of an archived group or course are frozen
        if (group.Status != GroupStatus.Active)
            return Error.Conflict("Group is archived.");

        var courseError = await CheckCourseOpenAsync(operation, courseId, ct);
        if (courseError is not null)
            return courseError;

        var foundMember = await ReadAsync(operation, "group-members", () => _context.GroupMembers
            .FirstOrDefaultAsync(m => m.GroupId == groupId && m.UserId == userId, ct), ct);
        if (foundMember.IsFailure)
            return foundMember.Error!;

        if (foundMember.Value is not { } member)
            return Error.NotFound("Group member not found.");

        member.IsDeleted = true;
        member.DeletedAt = DateTime.UtcNow;
        member.DeletedBy = _actor.UserId!.Value;
        member.UpdatedBy = _actor.UserId.Value;

        // A parallel request removed the member first (IsDeleted is a concurrency token).
        // Same answer as a repeated removal; its history and its audit event stay the first one's.
        var saveError = await SaveAsync(operation,
            ex => ex is DbUpdateConcurrencyException ? Error.NotFound("Group member not found.") : null,
            ct);
        if (saveError is not null)
            return saveError;

        // The change is already saved, so a cancelled request must not lose its audit record
        await _audit.RecordAsync(operation, groupId, AuditOutcome.Success, CancellationToken.None);

        return Result.Success();
    }

    // New groups and member changes only in an active course (ACC-01 archiving stops new enrollments)
    private async Task<Error?> CheckCourseOpenAsync(string operation, Guid courseId, CancellationToken ct)
    {
        var state = await ReadAsync(operation, "course-state", () => _courseStates.GetStateAsync(courseId, ct), ct);
        if (state.IsFailure)
            return state.Error!;

        return state.Value switch
        {
            CourseState.Active => null,
            CourseState.Archived => Error.Conflict("Course is archived."),
            _ => CourseNotFound()
        };
    }

    // null means the caller is an active teacher of the course. A technical failure of a reader is
    // Unavailable, never NotFound, so it is not audited or answered as a denial.
    private async Task<Error?> CheckTeacherAccessAsync(string operation, Guid courseId, CancellationToken ct)
    {
        if (!_actor.IsAuthenticated || _actor.UserId is not { } userId)
            return Error.Unauthorized("Sign in first.");

        if (courseId == Guid.Empty)
            return Error.Validation("Invalid course ID.");

        var status = await ReadAsync(operation, "teacher-account-status",
            () => _accountStatusReader.GetStatusAsync(userId, ct), ct);
        if (status.IsFailure)
            return status.Error!;

        // A blocked teacher manages nothing
        if (status.Value != AccountStatus.Active)
            return CourseNotFound();

        var teacher = await ReadAsync(operation, "teacher-course-membership",
            () => _membershipReader.FindAsync(userId, courseId, ct), ct);
        if (teacher.IsFailure)
            return teacher.Error!;

        // Same answer as a missing course, a denial must not show the course exists
        if (teacher.Value is not { } membership ||
            !membership.Active ||
            membership.CourseId != courseId ||
            membership.Role != CourseRole.Teacher)
        {
            return CourseNotFound();
        }

        return null;
    }

    // Anonymous calls have no actor to record, a denial of a signed-in caller is audited. The denial
    // stands even when its audit record is lost; the lost record is logged, never turned into an allow
    // or a different answer. Defects and caller cancellation still propagate.
    private async Task<Error> DeniedAsync(string operation, Guid resourceId, Error error, CancellationToken ct)
    {
        if (error.Type != ErrorType.NotFound)
            return error;

        try
        {
            await _audit.RecordAsync(operation, resourceId, AuditOutcome.Denied, ct);
        }
        catch (Exception ex) when (IsTechnicalFailure(ex, ct))
        {
            _logger.LogError(
                "ACC-06 group denial audit record lost. Operation: {Operation}. ExceptionType: {ExceptionType}. CauseType: {CauseType}. CorrelationId: {CorrelationId}",
                operation, ex.GetType().FullName, Innermost(ex).GetType().FullName, _correlation.CorrelationId);
        }

        return error;
    }

    // Dependency boundary: one reader call or one query. Only a supported technical failure becomes a
    // Result failure; nothing has been written yet, so the answer is plain Unavailable.
    private async Task<Result<T>> ReadAsync<T>(string operation, string dependency, Func<Task<T>> read, CancellationToken ct)
    {
        try
        {
            return Result<T>.Success(await read());
        }
        catch (Exception ex) when (IsTechnicalFailure(ex, ct))
        {
            _logger.LogWarning(
                "ACC-06 group dependency failed. Operation: {Operation}. Dependency: {Dependency}. ExceptionType: {ExceptionType}. CauseType: {CauseType}. CorrelationId: {CorrelationId}",
                operation, dependency, ex.GetType().FullName, Innermost(ex).GetType().FullName, _correlation.CorrelationId);
            return Error.Unavailable(UnavailableMessage);
        }
    }

    /// <summary>
    /// Saves the pending change. null means saved. <paramref name="expectedFailure"/> maps the known
    /// business outcomes (unique index, concurrency token); a supported technical failure is Unavailable.
    /// Anything that did not save leaves nothing tracked, so a later save on the same context cannot
    /// write it. There is no retry: the outcome of a lost connection is unknown.
    /// </summary>
    private async Task<Error?> SaveAsync(string operation, Func<DbUpdateException, Error?> expectedFailure, CancellationToken ct)
    {
        var saved = false;
        try
        {
            await _context.SaveChangesAsync(ct);
            saved = true;
            return null;
        }
        catch (DbUpdateException ex) when (expectedFailure(ex) is { } expected)
        {
            return expected;
        }
        catch (Exception ex) when (IsTechnicalFailure(ex, ct))
        {
            var rejected = IsDefinitelyNotSaved(ex);
            _logger.LogError(
                "ACC-06 group change failed. Operation: {Operation}. Outcome: {Outcome}. ExceptionType: {ExceptionType}. CauseType: {CauseType}. CorrelationId: {CorrelationId}",
                operation, rejected ? "NotSaved" : "Unconfirmed", ex.GetType().FullName,
                Innermost(ex).GetType().FullName, _correlation.CorrelationId);
            return Error.Unavailable(rejected ? UnavailableMessage : UnconfirmedMessage);
        }
        finally
        {
            if (!saved)
                _context.ClearChangeTracker();
        }
    }

    /// <summary>
    /// Supported technical failures of a dependency: a server error of an unavailability state (see
    /// <see cref="UnavailableClasses"/>), a client side database error (connection, socket, protocol
    /// timeout), a timeout, an HTTP failure of a remote reader, a cancellation the caller did not ask for
    /// (a dependency timeout), or any exception that wraps one of these (EF Core wraps save errors and
    /// transient connection errors). Not included: the caller's own cancellation, any other server error
    /// (for example 42601 syntax or 23xxx integrity) and every other exception, such as a programming defect.
    /// </summary>
    private static bool IsTechnicalFailure(Exception ex, CancellationToken ct) =>
        ex switch
        {
            OperationCanceledException => !ct.IsCancellationRequested,
            PostgresException postgres => IsUnavailableState(postgres.SqlState),
            DbException or TimeoutException or HttpRequestException => true,
            _ => ex.InnerException is { } inner && IsTechnicalFailure(inner, ct)
        };

    private static bool IsUnavailableState(string sqlState) =>
        sqlState == PostgresErrorCodes.LockNotAvailable
        || UnavailableClasses.Contains(sqlState[..2]);

    /// <summary>
    /// True only when the server answered the save with an ordinary error (severity ERROR), which rolls
    /// the statement back. Everything else leaves the outcome uncertain: no answer at all (connection lost,
    /// timeout), a FATAL or PANIC (the session ended, possibly after the commit), class 08 (including
    /// 08007 transaction resolution unknown) and 40003 statement completion unknown.
    /// </summary>
    private static bool IsDefinitelyNotSaved(Exception ex) =>
        FindInChain<PostgresException>(ex) is { InvariantSeverity: "ERROR" } postgres
        && !postgres.SqlState.StartsWith("08", StringComparison.Ordinal)
        && postgres.SqlState != PostgresErrorCodes.StatementCompletionUnknown;

    private static T? FindInChain<T>(Exception? ex) where T : Exception
    {
        for (; ex is not null; ex = ex.InnerException)
        {
            if (ex is T match)
                return match;
        }

        return null;
    }

    private static Exception Innermost(Exception ex)
    {
        while (ex.InnerException is { } inner)
            ex = inner;
        return ex;
    }

    private static GroupDto ToDto(Guid id, Guid courseId, string name, GroupStatus status) =>
        new(id, courseId, name, status.ToString());

    // Two requests passed the check at the same time, the unique index caught the second one
    private static bool IsUniqueViolation(DbUpdateException ex) =>
        ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };

    private static Error CourseNotFound() => Error.NotFound("Course not found.");
}
