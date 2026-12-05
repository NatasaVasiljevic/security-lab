// ASN-04 / ASN-06 TIM 15 (member 5: audit and API)
using System.Globalization;
using Platform.Assignments.Domain.Models;
using Platform.Audit.Contracts;

namespace Platform.Api.Modules.Assignments.Commands;

/// <summary>
/// Builds the central Audit drafts of the assignment commands, exactly as the catalog (schema version 1) allows:
/// <c>assignment.deadline.extended</c> and <c>assignment.attempt.started</c> for Success and Failure. Refusals are
/// not built here: they are <c>access.denied</c> (see <see cref="AssignmentAuditWriter.ToCentralDraft"/>).
/// <para>
/// Every builder returns <c>null</c> instead of guessing: the course must be the platform course GUID that the
/// server read from the stored assignment, the student an account GUID and the attempt a GUID, never an index
/// number or other personal data. A <c>null</c> draft means "no central record": the caller raises an alarm, and
/// for a successful extension the store must not commit (Audit D3).
/// </para>
/// Member 1 uses <see cref="DeadlineExtended(StudentDeadlineOverride, string)"/> and
/// <see cref="ContextFor(StudentDeadlineOverride, string?)"/> in <c>IDeadlineExtensionStore.SaveAsync</c>, with
/// <c>ITransactionalAuditWriter</c> in the transaction of the new deadline; commit only after <c>IsRecorded</c>.
/// </summary>
public static class AssignmentAuditDrafts
{
    // Closed reason lists of the catalog entries (Platform.Audit AuditEventCatalog).
    public static readonly IReadOnlySet<string> DeadlineFailureReasons = new HashSet<string>(StringComparer.Ordinal)
    {
        "invalid_student", "archived", "not_enrolled", "invalid_deadline", "save_failed",
        AssignmentAuditReasonCodes.StorageUnavailable,
    };

    public static readonly IReadOnlySet<string> AttemptFailureReasons = new HashSet<string>(StringComparer.Ordinal)
    {
        AssignmentAuditReasonCodes.NotAvailable, AssignmentAuditReasonCodes.StorageUnavailable,
    };

    /// <summary>Success draft for the store (member 1), from the override that is being saved.</summary>
    public static AuditEventDraft? DeadlineExtended(StudentDeadlineOverride value, string courseId)
    {
        ArgumentNullException.ThrowIfNull(value);
        return DeadlineExtended(
            AuditOutcome.Success,
            value.AssignmentId,
            courseId,
            value.StudentId,
            value.PreviousDueAtUtc,
            value.DueAtUtc,
            reasonCode: null);
    }

    /// <summary>
    /// Trusted context for the transactional write: the extending instructor (from the session, stored in the
    /// override) and the correlation ID of the request. Null when the actor is not a GUID.
    /// </summary>
    public static AuditContext? ContextFor(StudentDeadlineOverride value, string? correlationId)
    {
        ArgumentNullException.ThrowIfNull(value);
        return TryGuid(value.ExtendedById, out var actor) && !string.IsNullOrWhiteSpace(correlationId)
            ? new AuditContext(AuditActor.ForUser(actor), correlationId)
            : null;
    }

    public static AuditEventDraft? DeadlineExtended(
        AuditOutcome outcome,
        Guid assignmentId,
        string? courseId,
        string? studentId,
        DateTimeOffset? previousDueAtUtc,
        DateTimeOffset? newDueAtUtc,
        string? reasonCode)
    {
        if (outcome is not (AuditOutcome.Success or AuditOutcome.Failure)
            || assignmentId == Guid.Empty
            || !TryGuid(courseId, out var course))
        {
            return null;
        }

        var hasStudent = TryGuid(studentId, out var student);
        var details = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["assignmentId"] = assignmentId.ToString("D"),
        };

        if (outcome == AuditOutcome.Success)
        {
            if (!hasStudent || previousDueAtUtc is null || newDueAtUtc is null || reasonCode is not null)
            {
                return null;
            }
        }
        else if (reasonCode is null || !DeadlineFailureReasons.Contains(reasonCode))
        {
            return null;
        }

        if (previousDueAtUtc is { } previous)
        {
            details["previousDueAt"] = Timestamp(previous);
        }

        if (newDueAtUtc is { } next)
        {
            details["newDueAt"] = Timestamp(next);
        }

        if (outcome == AuditOutcome.Failure)
        {
            details["reasonCode"] = reasonCode!;
        }

        return new AuditEventDraft(
            AuditEventTypes.AssignmentDeadlineExtended,
            outcome,
            course,
            hasStudent ? new AuditResourceRef(AuditResourceTypes.Account, student.ToString("D")) : null,
            details);
    }

    public static AuditEventDraft? AttemptStarted(
        AuditOutcome outcome,
        Guid assignmentId,
        string? courseId,
        Guid? attemptId,
        string? reasonCode)
    {
        if (assignmentId == Guid.Empty || !TryGuid(courseId, out var course))
        {
            return null;
        }

        var details = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["assignmentId"] = assignmentId.ToString("D"),
        };

        switch (outcome)
        {
            case AuditOutcome.Success when attemptId is { } attempt && attempt != Guid.Empty && reasonCode is null:
                return new AuditEventDraft(
                    AuditEventTypes.AssignmentAttemptStarted,
                    AuditOutcome.Success,
                    course,
                    new AuditResourceRef(AuditResourceTypes.Attempt, attempt.ToString("D")),
                    details);

            case AuditOutcome.Failure when reasonCode is not null && AttemptFailureReasons.Contains(reasonCode):
                details["reasonCode"] = reasonCode;
                return new AuditEventDraft(AuditEventTypes.AssignmentAttemptStarted, AuditOutcome.Failure, course, Details: details);

            default:
                return null;
        }
    }

    // UtcTimestamp format of the catalog: ISO 8601, at most 7 fraction digits, ending with Z.
    internal static string Timestamp(DateTimeOffset value) =>
        value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture);

    private static bool TryGuid(string? value, out Guid id) =>
        Guid.TryParseExact(value, "D", out id) && id != Guid.Empty;
}
