using System.Data.Common;
using Platform.Audit.Application;
using Platform.Audit.Contracts;
using Team21.Acc.Core.Common;
using Team21.Acc.Core.Groups.Interfaces;

namespace Platform.Api.Modules.Team21.Integration;

internal sealed class TransactionalGroupAudit(
    ITransactionalAuditWriter writer,
    IAuditContextProvider contextProvider,
    ILogger<TransactionalGroupAudit> logger) : IGroupMutationAudit
{
    private const string UnavailableMessage = "Group change could not be recorded.";

    public ValueTask<Result> RecordGroupCreatedAsync(
        Guid actorId, Guid courseId, Guid groupId, DbTransaction transaction, CancellationToken ct = default) =>
        RecordAsync(AuditEventTypes.CourseGroupCreated, actorId, courseId, groupId, null, transaction, ct);

    public ValueTask<Result> RecordMemberAddedAsync(
        Guid actorId, Guid courseId, Guid groupId, Guid memberAccountId,
        DbTransaction transaction, CancellationToken ct = default) =>
        RecordAsync(AuditEventTypes.CourseGroupMemberAdded, actorId, courseId, groupId, memberAccountId, transaction, ct);

    public ValueTask<Result> RecordMemberRemovedAsync(
        Guid actorId, Guid courseId, Guid groupId, Guid memberAccountId,
        DbTransaction transaction, CancellationToken ct = default) =>
        RecordAsync(AuditEventTypes.CourseGroupMemberRemoved, actorId, courseId, groupId, memberAccountId, transaction, ct);

    private async ValueTask<Result> RecordAsync(
        string eventType, Guid actorId, Guid courseId, Guid groupId, Guid? memberAccountId,
        DbTransaction transaction, CancellationToken ct)
    {
        if (ct.IsCancellationRequested)
            return await ValueTask.FromCanceled<Result>(ct);

        var context = contextProvider.GetCurrentContext();
        if (actorId == Guid.Empty || courseId == Guid.Empty || groupId == Guid.Empty ||
            memberAccountId == Guid.Empty || context is null || context.Actor != AuditActor.ForUser(actorId))
            return Error.Unavailable(UnavailableMessage);

        var group = groupId.ToString("D");
        var draft = memberAccountId is { } member
            ? new AuditEventDraft(eventType, AuditOutcome.Success, CourseId: courseId,
                Resource: new AuditResourceRef(AuditResourceTypes.Account, member.ToString("D")),
                Details: new Dictionary<string, string> { ["groupId"] = group })
            : new AuditEventDraft(eventType, AuditOutcome.Success, CourseId: courseId,
                Resource: new AuditResourceRef(AuditResourceTypes.Group, group));
        var result = await writer.WriteAsync(draft, context, transaction, ct);

        if (result.Status == AuditWriteStatus.Rejected)
            ReportRejection(eventType, result.RejectionCode);

        if (ct.IsCancellationRequested)
            return await ValueTask.FromCanceled<Result>(ct);

        return result.IsRecorded ? Result.Success() : Error.Unavailable(UnavailableMessage);
    }

    private void ReportRejection(string eventType, AuditRejectionCode code)
    {
        try
        {
            logger.LogError("ACC-06 transactional Audit rejected {EventType}. Rejection code: {RejectionCode}.",
                eventType, code);
        }
        catch (Exception)
        {
            // Diagnostic failure must preserve the mandatory Audit failure or caller cancellation.
        }
    }
}
