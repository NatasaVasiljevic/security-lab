// ASN-05 TIM 13
using System.Text;
using Platform.Assignments.Contracts;
using Platform.Audit.Contracts;

namespace Platform.Api.Modules.Assignments;

// Hidden assignments go to the server log (inner adapter) and to the central audit as access.denied (AUD-01, AUD-21).
// Actor, time and correlation ID are set by Audit from the server context; only the action, the course and a
// reason code are sent (no student answers, titles or group IDs). An audit failure is a technical alarm in the
// log and never changes the list: a hidden assignment stays hidden, cancellation is passed on.
public sealed class AuditAssignmentVisibilityLog(
    IAssignmentVisibilityLog inner,
    IAssignmentRepository repository,
    IAuditWriter writer,
    ILogger<AuditAssignmentVisibilityLog> logger) : IAssignmentVisibilityLog
{
    public const string PolicyIdPrefix = "asn05.";
    public const string PolicyVersion = "v1";

    // Matches VisibleAssignmentsService.CheckFailedCode (a technical error in a check, not a policy decision).
    private const string CheckFailed = "CheckFailed";

    public async ValueTask RecordHiddenAsync(
        string studentId,
        Guid assignmentId,
        string reasonCode,
        CancellationToken cancellationToken = default)
    {
        await inner.RecordHiddenAsync(studentId, assignmentId, reasonCode, cancellationToken);

        try
        {
            var courseId = await FindCourseIdAsync(assignmentId, cancellationToken);

            // The decision is already made: do not let a cancelled request lose the record (Audit contract).
            var result = await writer.WriteAsync(ToDraft(courseId, reasonCode), CancellationToken.None);

            if (!result.IsRecorded)
            {
                logger.LogWarning(
                    "Assignment visibility audit not recorded: status={Status} rejection={Rejection}",
                    result.Status, result.RejectionCode);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Assignment visibility audit failed.");
        }
    }

    private async ValueTask<Guid?> FindCourseIdAsync(Guid assignmentId, CancellationToken cancellationToken)
    {
        var assignment = await repository.GetByIdAsync(assignmentId, cancellationToken);
        return assignment is not null && Guid.TryParse(assignment.CourseId, out var id) && id != Guid.Empty
            ? id
            : null;
    }

    public static AuditEventDraft ToDraft(Guid? courseId, string reasonCode) =>
        new(
            AuditEventTypes.AccessDenied,
            AuditOutcome.Denied,
            CourseId: courseId,
            Details: new Dictionary<string, string>
            {
                ["action"] = AssignmentActions.ListVisible,
                ["denialReason"] = reasonCode == CheckFailed ? "policy_error" : "policy_denied",
                ["policyId"] = PolicyIdPrefix + ToAuditCode(reasonCode),
                ["policyVersion"] = PolicyVersion,
            });

    // NotGroupMember -> not_group_member (format accepted by Audit).
    public static string ToAuditCode(string reasonCode)
    {
        var builder = new StringBuilder();
        foreach (var c in reasonCode)
        {
            if (char.IsUpper(c) && builder.Length > 0)
            {
                builder.Append('_');
            }

            builder.Append(char.ToLowerInvariant(c));
        }

        return builder.ToString();
    }
}
