using Platform.Assignments.Contracts;
using Platform.Assignments.Domain.Enums;
using Platform.Assignments.Domain.Models;
using Platform.Assignments.Domain.Results;
using Platform.Assignments.Domain.ValueObjects;

namespace Platform.Assignments.Application;

// ASN-06 TIM 15
/// <summary>
/// Use case "extend the deadline for one student". Only an authorized instructor of the assignment's
/// course may do it. The caller must pass the actor ID of the logged-in user as resolved on the server,
/// never an ID taken from a request body. Every outcome is recorded in the audit log.
/// Expected failures are returned as <see cref="ExtendDeadlineError"/> values; the service does not throw.
/// </summary>
public sealed class ExtendDeadlineService
{
    private readonly IAssignmentRepository _assignmentRepository;
    private readonly IDeadlineExtensionAuthorization _authorization;
    private readonly ICourseEnrollmentCheck _enrollment;
    private readonly IDeadlineExtensionStore _store;
    private readonly IDeadlineExtensionAuditWriter _audit;
    private readonly TimeProvider _timeProvider;

    public ExtendDeadlineService(
        IAssignmentRepository assignmentRepository,
        IDeadlineExtensionAuthorization authorization,
        ICourseEnrollmentCheck enrollment,
        IDeadlineExtensionStore store,
        IDeadlineExtensionAuditWriter audit,
        TimeProvider timeProvider)
    {
        _assignmentRepository = assignmentRepository;
        _authorization = authorization;
        _enrollment = enrollment;
        _store = store;
        _audit = audit;
        _timeProvider = timeProvider;
    }

    public async ValueTask<Result<StudentDeadlineOverride, ExtendDeadlineError>> ExtendDeadlineAsync(
        string actorId,
        Guid assignmentId,
        string studentId,
        DateTimeOffset newDueAtUtc,
        CancellationToken cancellationToken = default)
    {
        // 1. Authorize first, before any other data is read or changed.
        if (!PrincipalId.IsValid(actorId))
        {
            return await DenyAsync(assignmentId, null, studentId);
        }

        var assignment = await _assignmentRepository.GetByIdAsync(
            assignmentId, cancellationToken);

        if (assignment is null)
        {
            return await DenyAsync(assignmentId, null, studentId);
        }

        if (!await _authorization.CanExtendAsync(
            actorId, assignment.Id, assignment.CourseId, cancellationToken))
        {
            return await DenyAsync(assignment.Id, assignment.CourseId, studentId);
        }

        // 2. Validate. The caller is authorized from here on, so a failure is a "Failure" outcome.
        if (!PrincipalId.IsValid(studentId))
        {
            return await FailAsync(
                assignment, null, null, null,
                DeadlineExtensionReasonCodes.InvalidStudent,
                ExtendDeadlineError.InvalidStudent);
        }

        if (assignment.Status == AssignmentStatus.Archived)
        {
            return await FailAsync(
                assignment, studentId, null, null,
                DeadlineExtensionReasonCodes.Archived,
                ExtendDeadlineError.Archived);
        }

        if (!await _enrollment.IsActiveStudentAsync(
            studentId, assignment.CourseId, cancellationToken))
        {
            return await FailAsync(
                assignment, studentId, null, null,
                DeadlineExtensionReasonCodes.NotEnrolled,
                ExtendDeadlineError.NotEnrolled);
        }

        var now = _timeProvider.GetUtcNow();
        var newDue = newDueAtUtc.ToUniversalTime();

        var existing = await _store.GetAsync(
            assignment.Id, studentId, cancellationToken);
        var currentDue = assignment.GetEffectiveDueAtUtc(existing?.DueAtUtc);

        if (newDue <= currentDue || newDue <= now)
        {
            return await FailAsync(
                assignment, studentId, currentDue, newDue,
                DeadlineExtensionReasonCodes.InvalidDeadline,
                ExtendDeadlineError.InvalidDeadline);
        }

        // 3. Change and audit record are stored as one unit (fail-closed).
        var created = StudentDeadlineOverride.Create(
            assignment.Id, studentId, newDue, currentDue, actorId, now);

        if (created is not Result<StudentDeadlineOverride, OverrideCreationError>.Success success)
        {
            // Cannot happen after the checks above; kept so that nothing is stored if it ever does.
            return await FailAsync(
                assignment, studentId, currentDue, newDue,
                DeadlineExtensionReasonCodes.InvalidDeadline,
                ExtendDeadlineError.InvalidDeadline);
        }

        var successEntry = new DeadlineExtensionAuditEntry(
            DeadlineExtensionAuditOutcome.Success,
            assignment.Id,
            assignment.CourseId,
            studentId,
            currentDue,
            newDue,
            ReasonCode: null);

        var outcome = await _store.SaveAsync(
            success.Value, successEntry, cancellationToken);

        return outcome switch
        {
            DeadlineSaveOutcome.Saved =>
                Result<StudentDeadlineOverride, ExtendDeadlineError>.Ok(success.Value),

            DeadlineSaveOutcome.Conflict => await FailAsync(
                assignment, studentId, currentDue, newDue,
                DeadlineExtensionReasonCodes.Conflict,
                ExtendDeadlineError.Conflict),

            _ => await FailAsync(
                assignment, studentId, currentDue, newDue,
                DeadlineExtensionReasonCodes.SaveFailed,
                ExtendDeadlineError.StorageFailed)
        };
    }

    private async ValueTask<Result<StudentDeadlineOverride, ExtendDeadlineError>> DenyAsync(
        Guid assignmentId,
        string? courseId,
        string? studentId)
    {
        await TryAuditAsync(new DeadlineExtensionAuditEntry(
            DeadlineExtensionAuditOutcome.Denied,
            assignmentId,
            courseId,
            PrincipalId.IsValid(studentId) ? studentId : null,
            PreviousDueAtUtc: null,
            NewDueAtUtc: null,
            DeadlineExtensionReasonCodes.Forbidden));

        return Result<StudentDeadlineOverride, ExtendDeadlineError>.Fail(
            ExtendDeadlineError.Forbidden);
    }

    private async ValueTask<Result<StudentDeadlineOverride, ExtendDeadlineError>> FailAsync(
        Assignment assignment,
        string? studentId,
        DateTimeOffset? previousDueAtUtc,
        DateTimeOffset? newDueAtUtc,
        string reasonCode,
        ExtendDeadlineError error)
    {
        await TryAuditAsync(new DeadlineExtensionAuditEntry(
            DeadlineExtensionAuditOutcome.Failure,
            assignment.Id,
            assignment.CourseId,
            studentId,
            previousDueAtUtc,
            newDueAtUtc,
            reasonCode));

        return Result<StudentDeadlineOverride, ExtendDeadlineError>.Fail(error);
    }

    // A denial or a failure stays as it is even when its audit record cannot be written
    // (the writer returns false); an audit failure never grants access. The host adapter that
    // implements IDeadlineExtensionAuditWriter raises the technical alarm (no logger in this module).
    // CancellationToken.None: a cancelled HTTP request must not lose the record.
    private async ValueTask TryAuditAsync(DeadlineExtensionAuditEntry entry)
        => await _audit.TryWriteAsync(entry, CancellationToken.None);
}
