using System.Data.Common;
using Platform.Audit.Application;
using Platform.Audit.Contracts;
using Team21.Acc.Infrastructure.Courses.Services;

namespace Platform.Api.Modules.Team21.Integration;

internal sealed class TransactionalCourseAudit(
    ITransactionalAuditWriter transactionalWriter,
    IAuditWriter denialWriter,
    IAuditContextProvider contextProvider,
    ILogger<TransactionalCourseAudit> logger) : ICourseAudit
{
    public async ValueTask<bool> RecordChangeAsync(
        CourseAuditChange change, Guid courseId, Guid actorId, DbTransaction transaction, CancellationToken ct)
    {
        var context = contextProvider.GetCurrentContext();
        var eventType = change switch
        {
            CourseAuditChange.Created => AuditEventTypes.CourseCreated,
            CourseAuditChange.Archived => AuditEventTypes.CourseArchived,
            _ => null
        };
        if (eventType is null || courseId == Guid.Empty ||
            actorId == Guid.Empty || context?.Actor != AuditActor.ForUser(actorId))
            return false;

        var draft = new AuditEventDraft(eventType, AuditOutcome.Success, CourseId: courseId,
            Resource: new AuditResourceRef(AuditResourceTypes.Course, courseId.ToString("D")));
        var result = await transactionalWriter.WriteAsync(draft, context!, transaction, ct);
        return result.IsRecorded;
    }

    public Task RecordCreationDeniedAsync() => RecordDenialAsync("course.create", "policy_denied");

    public Task RecordArchiveDeniedAsync() => RecordDenialAsync("course.archive");

    private async Task RecordDenialAsync(string action, string? reason = null)
    {
        // This service-level denial follows ACC-05 Allow and gets its own bounded Audit write.
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        var details = new Dictionary<string, string> { ["action"] = action };
        if (reason is not null)
            details["denialReason"] = reason;
        var draft = new AuditEventDraft(AuditEventTypes.AccessDenied, AuditOutcome.Denied, Details: details);

        try
        {
            var result = await denialWriter.WriteAsync(draft, deadline.Token);
            if (!result.IsRecorded)
                logger.LogError("ACC-01 denial for {Action} was not recorded. Audit status: {AuditStatus}.", action, result.Status);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            logger.LogError("ACC-01 denial Audit for {Action} timed out.", action);
        }
        catch (Exception)
        {
            logger.LogError("ACC-01 denial Audit for {Action} failed.", action);
        }
    }
}
