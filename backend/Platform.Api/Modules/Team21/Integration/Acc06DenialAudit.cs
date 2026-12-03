using Platform.Access.Domain.Constants;
using Platform.Audit.Contracts;
using Team21.Acc.Core.Common;
using Team21.Acc.Core.Groups;
using Team21.Acc.Core.Groups.Interfaces;
using Team21.Acc.Core.Groups.Visibility;
using Team21.Acc.Core.Groups.Visibility.Interfaces;

namespace Platform.Api.Modules.Team21.Integration;

internal sealed class Acc06DenialAudit(
    IAuditWriter writer, ILogger<Acc06DenialAudit> logger) : IGroupDenialAudit, IMaterialReadDenialAudit
{
    private const string WriteFailure = "The ACC-06 denial could not be recorded.";

    public ValueTask<Result> RecordConfirmedDenialAfterAccessAllowAsync(
        GroupDenialAction action, Guid? verifiedCourseId = null)
    {
        var actionId = action switch
        {
            GroupDenialAction.Create => AccessActions.GroupCreate.Id,
            GroupDenialAction.AddMember => AccessActions.GroupMemberAdd.Id,
            GroupDenialAction.RemoveMember => AccessActions.GroupMemberRemove.Id,
            _ => null
        };

        return actionId is null
            ? ValueTask.FromResult<Result>(Error.Validation("Unsupported group denial action."))
            : RecordAsync(actionId, verifiedCourseId);
    }

    public ValueTask<Result> RecordConfirmedDenialAfterAccessAllowAsync(
        MaterialRef material, DenialReason reason, Guid? courseIdFromStoredRule = null)
    {
        if (material is null || material.MaterialId == Guid.Empty || !Enum.IsDefined(material.Type))
            return ValueTask.FromResult<Result>(Error.Validation("Invalid material reference."));

        var action = AccessActions.MaterialRead.Id;
        return reason switch
        {
            DenialReason.NoRule => RecordAsync(action, null),
            DenialReason.NotCourseMember or DenialReason.NotInGroup or DenialReason.CourseArchived =>
                RecordAsync(action, courseIdFromStoredRule, "policy_denied"),
            DenialReason.AccountNotActive =>
                RecordAsync(action, courseIdFromStoredRule, "account_not_active"),
            _ => ValueTask.FromResult<Result>(Error.Validation("Unsupported material denial reason."))
        };
    }

    private async ValueTask<Result> RecordAsync(string action, Guid? courseId, string? reason = null)
    {
        var details = new Dictionary<string, string> { ["action"] = action };
        if (reason is not null)
            details["denialReason"] = reason;

        var draft = new AuditEventDraft(AuditEventTypes.AccessDenied, AuditOutcome.Denied,
            CourseId: courseId == Guid.Empty ? null : courseId, Details: details);

        // Only the independent Audit write gets this deadline. The request has already been denied.
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        AuditWriteResult result;
        try
        {
            result = await writer.WriteAsync(draft, deadline.Token);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            ReportFailure(action, "DeadlineExceeded");
            return Error.Unavailable(WriteFailure);
        }
        catch (Exception error)
        {
            // An unexpected writer failure is a technical error, while the service denial still stands.
            ReportFailure(action, error.GetType().Name);
            return Error.Internal(WriteFailure);
        }

        if (result.IsRecorded)
            return Result.Success();

        ReportFailure(action, result.Status.ToString(), result.RejectionCode);
        return result.Status == AuditWriteStatus.Unavailable
            ? Error.Unavailable(WriteFailure)
            : Error.Internal(WriteFailure);
    }

    private void ReportFailure(string action, string failure, AuditRejectionCode rejection = AuditRejectionCode.None)
    {
        try
        {
            logger.LogError("ACC-06 Audit {EventType} for {Action} was not confirmed. Failure: {Failure}. Rejection: {Rejection}.",
                AuditEventTypes.AccessDenied, action, failure, rejection);
        }
        catch (Exception)
        {
            // Logging must preserve the Audit failure result and the original denial.
        }
    }
}
