using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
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
/// keep propagating. A technical failure of the denial audit sink keeps the denial and logs the lost
/// record.
/// </para>
/// <para>
/// Mutations (BL-SH-01) are atomic with their central Audit record: one explicit transaction holds the
/// group change and the <see cref="IGroupMutationAudit"/> record, and it is committed only after the
/// Audit write is confirmed. Success is returned only after a confirmed commit. Before the commit nothing
/// is confirmed; a failure while committing leaves the outcome unknown and is reported as unconfirmed,
/// never as rolled back and never retried. A change that did not commit leaves nothing tracked. If the
/// cleanup itself fails, this service stops using its (request scoped) context.
/// </para>
/// </summary>
public class GroupService : IGroupService
{
    private const string UnavailableMessage = "Group management is temporarily unavailable.";
    private const string UnconfirmedMessage = "The group change could not be confirmed.";
    // Same text as the central adapter's answer: the Audit record, and so the change, was not written
    private const string NotRecordedMessage = "Group change could not be recorded.";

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
    private readonly IGroupMutationAudit _mutationAudit;
    private readonly IGroupDenialAudit _denialAudit;
    private readonly IAuditTrail _audit;
    private readonly ICorrelationContext _correlation;
    private readonly ILogger<GroupService> _logger;

    // Set when cleaning up after a mutation failed: the context may still hold or point at an unfinished
    // change, so this service does not use it again (the context lives as long as the request scope).
    private bool _contextUnavailable;

    public GroupService(
        IGroupsDbContext context,
        ICurrentActor actor,
        ICourseMembershipReader membershipReader,
        IAccountStatusReader accountStatusReader,
        ICourseStateReader courseStates,
        IGroupMutationAudit mutationAudit,
        IGroupDenialAudit denialAudit,
        IAuditTrail audit,
        ICorrelationContext correlation,
        ILogger<GroupService> logger)
    {
        _context = context;
        _actor = actor;
        _membershipReader = membershipReader;
        _accountStatusReader = accountStatusReader;
        _courseStates = courseStates;
        _mutationAudit = mutationAudit;
        _denialAudit = denialAudit;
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
        if (_contextUnavailable)
            return Error.Unavailable(UnavailableMessage);

        var access = await CheckTeacherAccessAsync(operation, courseId, ct);
        if (access.Error is { } accessError)
            return await DeniedAsync(operation, GroupDenialAction.Create, diagnosticResourceId: courseId, access, accessError, ct);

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

        var actorId = _actor.UserId!.Value;
        var saveError = await SaveAsync(operation,
            ex => IsUniqueViolation(ex) ? Error.Conflict("A group with this name already exists in the course.") : null,
            transaction => _mutationAudit.RecordGroupCreatedAsync(actorId, courseId, group.Id, transaction, ct),
            ct);
        if (saveError is not null)
            return saveError;

        return Result<GroupDto>.Success(ToDto(group.Id, group.CourseId, group.Name, group.Status));
    }

    public async Task<Result<IReadOnlyList<GroupDto>>> GetGroupsAsync(
        Guid courseId,
        CancellationToken ct = default)
    {
        const string operation = "group.list";
        if (_contextUnavailable)
            return Error.Unavailable(UnavailableMessage);

        // Reads keep their answer and are not centrally audited as denials (group.read is not mapped)
        var accessError = (await CheckTeacherAccessAsync(operation, courseId, ct)).Error;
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
        if (_contextUnavailable)
            return Error.Unavailable(UnavailableMessage);

        // Reads keep their answer and are not centrally audited as denials (group.read is not mapped)
        var accessError = (await CheckTeacherAccessAsync(operation, courseId, ct)).Error;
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
        if (_contextUnavailable)
            return Error.Unavailable(UnavailableMessage);

        // Reads keep their answer and are not centrally audited as denials (group.read is not mapped)
        var accessError = (await CheckTeacherAccessAsync(operation, courseId, ct)).Error;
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
        if (_contextUnavailable)
            return Error.Unavailable(UnavailableMessage);

        var access = await CheckTeacherAccessAsync(operation, courseId, ct);
        if (access.Error is { } accessError)
            return await DeniedAsync(operation, GroupDenialAction.AddMember, diagnosticResourceId: groupId, access, accessError, ct);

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

        var actorId = _actor.UserId!.Value;
        var saveError = await SaveAsync(operation,
            ex => IsUniqueViolation(ex) ? Error.Conflict("Student is already a member of this group.") : null,
            transaction => _mutationAudit.RecordMemberAddedAsync(actorId, courseId, groupId, userId, transaction, ct),
            ct);
        if (saveError is not null)
            return saveError;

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
        if (_contextUnavailable)
            return Error.Unavailable(UnavailableMessage);

        var access = await CheckTeacherAccessAsync(operation, courseId, ct);
        if (access.Error is { } accessError)
            return await DeniedAsync(operation, GroupDenialAction.RemoveMember, diagnosticResourceId: groupId, access, accessError, ct);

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
        var actorId = _actor.UserId!.Value;
        var saveError = await SaveAsync(operation,
            ex => ex is DbUpdateConcurrencyException ? Error.NotFound("Group member not found.") : null,
            transaction => _mutationAudit.RecordMemberRemovedAsync(actorId, courseId, groupId, userId, transaction, ct),
            ct);
        if (saveError is not null)
            return saveError;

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

    // How the teacher check ended. Only ConfirmedRoleDenial may be recorded as a central access.denied:
    // a successful lookup returned the caller's active membership in exactly this course with another
    // role. Refused covers every other unsuccessful answer, including a missing membership, which the
    // current reader also returns when its source fails (BL-M1-04), so it proves nothing.
    private enum TeacherAccessKind
    {
        Teacher = 1,
        Refused = 2,
        ConfirmedRoleDenial = 3
    }

    // VerifiedCourseId is set only for ConfirmedRoleDenial: the course of the caller's active membership,
    // checked to be exactly the requested course. It is the only course ID handed to the central record.
    private readonly record struct TeacherAccess(TeacherAccessKind Kind, Error? Error, Guid? VerifiedCourseId = null)
    {
        public static TeacherAccess Granted { get; } = new(TeacherAccessKind.Teacher, null);

        public static TeacherAccess Refuse(Error error) => new(TeacherAccessKind.Refused, error);
    }

    // Teacher means the caller is an active teacher of the course. A technical failure of a reader is
    // Unavailable, never NotFound, so it is not audited or answered as a denial.
    private async Task<TeacherAccess> CheckTeacherAccessAsync(string operation, Guid courseId, CancellationToken ct)
    {
        if (!_actor.IsAuthenticated || _actor.UserId is not { } userId)
            return TeacherAccess.Refuse(Error.Unauthorized("Sign in first."));

        if (courseId == Guid.Empty)
            return TeacherAccess.Refuse(Error.Validation("Invalid course ID."));

        var status = await ReadAsync(operation, "teacher-account-status",
            () => _accountStatusReader.GetStatusAsync(userId, ct), ct);
        if (status.IsFailure)
            return TeacherAccess.Refuse(status.Error!);

        // A blocked teacher manages nothing
        if (status.Value != AccountStatus.Active)
            return TeacherAccess.Refuse(CourseNotFound());

        var teacher = await ReadAsync(operation, "teacher-course-membership",
            () => _membershipReader.FindAsync(userId, courseId, ct), ct);
        if (teacher.IsFailure)
            return TeacherAccess.Refuse(teacher.Error!);

        // Same answer as a missing course, a denial must not show the course exists
        if (teacher.Value is not { } membership ||
            !membership.Active ||
            membership.CourseId != courseId)
        {
            return TeacherAccess.Refuse(CourseNotFound());
        }

        return membership.Role switch
        {
            CourseRole.Teacher => TeacherAccess.Granted,
            CourseRole.Student or CourseRole.Assistant =>
                new TeacherAccess(TeacherAccessKind.ConfirmedRoleDenial, CourseNotFound(), membership.CourseId),
            _ => TeacherAccess.Refuse(CourseNotFound())
        };
    }

    // Anonymous calls have no actor to record, a denial of a signed-in caller is audited. The denial
    // stands even when its audit record is lost; the lost record is logged, never turned into an allow
    // or a different answer. Defects and caller cancellation still propagate.
    // A confirmed role denial (see TeacherAccessKind) is also recorded once as a central access.denied.
    // The mutation endpoints reach this service only after central Access allowed the request, so the
    // central record does not repeat an Access denial. The adapter has its own deadline and reports a lost
    // record as a Result; the answer stays the same 404. The central record carries the course verified by
    // the caller's active membership (Member 1 mapping); the local record keeps its diagnostic resource ID,
    // which is the group for member changes and never stands in for the course.
    private async Task<Error> DeniedAsync(
        string operation, GroupDenialAction action, Guid diagnosticResourceId, TeacherAccess access, Error error,
        CancellationToken ct)
    {
        if (error.Type != ErrorType.NotFound)
            return error;

        try
        {
            await _audit.RecordAsync(operation, diagnosticResourceId, AuditOutcome.Denied, ct);
        }
        catch (Exception ex) when (IsTechnicalFailure(ex, ct))
        {
            _logger.LogError(
                "ACC-06 group denial audit record lost. Operation: {Operation}. ExceptionType: {ExceptionType}. CauseType: {CauseType}. CorrelationId: {CorrelationId}",
                operation, ex.GetType().FullName, Innermost(ex).GetType().FullName, _correlation.CorrelationId);
        }

        if (access is not { Kind: TeacherAccessKind.ConfirmedRoleDenial, VerifiedCourseId: { } verifiedCourseId })
            return error;

        var recorded = await _denialAudit.RecordConfirmedDenialAfterAccessAllowAsync(action, verifiedCourseId);
        if (recorded.IsFailure)
        {
            _logger.LogWarning(
                "ACC-06 confirmed group denial was not recorded by central Audit; the denial stands. Operation: {Operation}. ErrorType: {ErrorType}. CorrelationId: {CorrelationId}",
                operation, recorded.Error!.Type, _correlation.CorrelationId);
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

    private enum SavePhase
    {
        Begin,
        Save,
        Audit,
        Commit
    }

    /// <summary>
    /// Commits the pending change together with its central Audit record (BL-SH-01). null means the
    /// commit is confirmed. Order: open the transaction, save the change, record Audit in that same
    /// transaction, check the caller's cancellation, commit. <paramref name="expectedFailure"/> maps the
    /// known business outcomes of the save (unique index, concurrency token). Audit failure is never
    /// success. A supported technical failure before the commit means nothing was committed; while
    /// committing it means the outcome is unknown unless the server answered with an ordinary error.
    /// There is no retry. The caller's cancellation propagates in every phase.
    /// </summary>
    private async Task<Error?> SaveAsync(
        string operation,
        Func<DbUpdateException, Error?> expectedFailure,
        Func<DbTransaction, ValueTask<Result>> recordAudit,
        CancellationToken ct)
    {
        IDbContextTransaction? transaction = null;
        var phase = SavePhase.Begin;
        var committed = false;
        try
        {
            transaction = await _context.BeginTransactionAsync(ct);

            phase = SavePhase.Save;
            await _context.SaveChangesAsync(ct);

            // The same transaction carries the change and its Audit record
            phase = SavePhase.Audit;
            var recorded = await recordAudit(transaction.GetDbTransaction());
            if (recorded.IsFailure)
            {
                _logger.LogWarning(
                    "ACC-06 group change was not recorded by Audit and is not committed. Operation: {Operation}. CorrelationId: {CorrelationId}",
                    operation, _correlation.CorrelationId);
                return recorded.Error!;
            }

            if (ct.IsCancellationRequested)
                return await Task.FromCanceled<Error?>(ct);

            phase = SavePhase.Commit;
            await transaction.CommitAsync(ct);
            committed = true;
            return null;
        }
        catch (DbUpdateException ex) when (phase == SavePhase.Save && expectedFailure(ex) is { } expected)
        {
            return expected;
        }
        catch (Exception ex) when (IsTechnicalFailure(ex, ct))
        {
            return TechnicalSaveFailure(operation, phase, ex);
        }
        finally
        {
            await CleanUpAsync(operation, transaction, committed, phase == SavePhase.Commit);
        }
    }

    // Before the commit no COMMIT was sent, so nothing is committed. While committing, only an ordinary
    // server error proves the commit failed; anything else (no answer, FATAL, 08xxx, 40003) is unknown.
    private Error TechnicalSaveFailure(string operation, SavePhase phase, Exception ex)
    {
        var unconfirmed = phase == SavePhase.Commit && !IsDefinitelyNotSaved(ex);
        _logger.LogError(
            "ACC-06 group change failed. Operation: {Operation}. Phase: {Phase}. Outcome: {Outcome}. ExceptionType: {ExceptionType}. CauseType: {CauseType}. CorrelationId: {CorrelationId}",
            operation, phase, unconfirmed ? "Unconfirmed" : "NotSaved", ex.GetType().FullName,
            Innermost(ex).GetType().FullName, _correlation.CorrelationId);

        return Error.Unavailable(
            unconfirmed ? UnconfirmedMessage
            : phase == SavePhase.Audit ? NotRecordedMessage
            : UnavailableMessage);
    }

    /// <summary>
    /// Disposes the transaction on every exit and forgets a change that did not commit, so a later save
    /// on the same context cannot write it. A failure of the cleanup itself never replaces the outcome
    /// already decided (result, cancellation or exception): it is logged and the context is not used again.
    /// </summary>
    private async ValueTask CleanUpAsync(string operation, IDbContextTransaction? transaction, bool committed, bool commitAttempted)
    {
        Exception? disposalError = null;
        Exception? trackerError = null;

        if (transaction is not null)
        {
            try
            {
                await transaction.DisposeAsync();
            }
            catch (Exception error)
            {
                // Cleanup boundary: the primary outcome stands, the failure is logged below
                disposalError = error;
            }
        }

        if (!committed)
        {
            try
            {
                _context.ClearChangeTracker();
            }
            catch (Exception error)
            {
                // Cleanup boundary: the primary outcome stands, the failure is logged below
                trackerError = error;
            }
        }

        if (disposalError is null && trackerError is null)
            return;

        _contextUnavailable = true;
        var commitState = committed ? "Confirmed" : commitAttempted ? "Unconfirmed" : "NotAttempted";
        if (disposalError is not null)
            LogCleanupFailure(operation, "transaction disposal", commitState, disposalError);
        if (trackerError is not null)
            LogCleanupFailure(operation, "change tracker clear", commitState, trackerError);
    }

    private void LogCleanupFailure(string operation, string step, string commitState, Exception error)
    {
        try
        {
            _logger.LogError(
                "ACC-06 group {CleanupStep} failed. Operation: {Operation}. CommitState: {CommitState}. ExceptionType: {ExceptionType}. CorrelationId: {CorrelationId}",
                step, operation, commitState, error.GetType().FullName, _correlation.CorrelationId);
        }
        catch (Exception)
        {
            // Best-effort diagnostics: a failing logger must not replace the outcome already decided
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
