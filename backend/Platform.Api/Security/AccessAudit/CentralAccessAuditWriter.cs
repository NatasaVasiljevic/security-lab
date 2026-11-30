using Platform.Access.Contracts;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Audit.Contracts;

namespace Platform.Api.Security.AccessAudit;

public sealed class CentralAccessAuditWriter(
    IAccessDeniedAuditMapper mapper,
    IServiceScopeFactory scopes,
    ILogger<CentralAccessAuditWriter> logger) : IAccessAuditWriter
{
    public async ValueTask WriteAsync(
        AccessRequest request,
        AccessDecision decision,
        CancellationToken cancellationToken = default)
    {
        var outcome = await WriteResultAsync(request, decision, cancellationToken);
        var status = outcome switch
        {
            AccessAuditWriteOutcome.Recorded or AccessAuditWriteOutcome.Skipped => null,
            AccessAuditWriteOutcome.InvalidSubjectId => "invalid_subject_id",
            AccessAuditWriteOutcome.Rejected or AccessAuditWriteOutcome.Unavailable => outcome.ToString(),
            _ => "failed"
        };
        if (status is not null)
        {
            LogAuditLost(status, decision.CorrelationId);
        }
    }

    public async ValueTask<AccessAuditWriteOutcome> WriteResultAsync(
        AccessRequest request,
        AccessDecision decision,
        CancellationToken cancellationToken = default)
    {
        if (decision.Outcome == AccessOutcome.Allow)
        {
            return AccessAuditWriteOutcome.Skipped;
        }

        var context = mapper.CreateContext(request, decision);
        if (context.Error?.Code == AccessErrorCode.InvalidSubject)
        {
            return AccessAuditWriteOutcome.InvalidSubjectId;
        }

        if (context.Value is not { } auditContext || mapper.CreateDraft(request, decision).Value is not { } draft)
        {
            return AccessAuditWriteOutcome.Failed;
        }

        await using var scope = scopes.CreateAsyncScope();
        if (scope.ServiceProvider.GetService<ITrustedAuditWriter>() is not { } writer)
        {
            return AccessAuditWriteOutcome.Unavailable;
        }
        var result = await writer.WriteAsync(draft, auditContext, cancellationToken);

        return result.Status switch
        {
            AuditWriteStatus.Recorded => AccessAuditWriteOutcome.Recorded,
            AuditWriteStatus.Rejected => AccessAuditWriteOutcome.Rejected,
            AuditWriteStatus.Unavailable => AccessAuditWriteOutcome.Unavailable,
            _ => AccessAuditWriteOutcome.Failed
        };
    }

    private void LogAuditLost(string status, string correlationId) =>
        logger.LogError(
            AccessAuditEventIds.Lost,
            "Access denial audit was not saved. EventType: {EventType}, Status: {Status}, CorrelationId: {CorrelationId}",
            AccessAuditEventIds.DeniedEventType,
            status,
            correlationId);
}
