using Platform.Access.Contracts;
using Platform.Access.Domain.Models;
using Platform.Access.Domain.Enums;
using Platform.Api.Services.Audit;
using Platform.Audit.Contracts;

namespace Platform.Api.Security.RevisionAuthorization;

public sealed class RevisionAccessAuditWriter(
    ITrustedAuditWriter auditWriter,
    IRevisionAuditContextProvider contextProvider,
    ILogger<RevisionAccessAuditWriter> logger) : IAccessAuditWriter
{
    public async ValueTask WriteAsync(
        AccessRequest request,
        AccessDecision decision,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (decision.Outcome != AccessOutcome.Deny || !RevisionActions.IsKnown(request.Action))
            return;

        var result = await WriteResultAsync(request, decision, cancellationToken);
        if (!result.IsRecorded)
            logger.LogError(AccessAuditEventIds.Lost,
                "REV-05 audit was not recorded. Status: {Status}. CorrelationId: {CorrelationId}",
                result.Status, decision.CorrelationId);
    }

    /// <summary>
    /// Explicit write result for callers that can handle it. The void Access adapter above keeps denials
    /// denied and raises the standard lost-audit alarm, without changing the shared Access interface.
    /// </summary>
    public async ValueTask<AuditWriteResult> WriteResultAsync(
        AccessRequest request, AccessDecision decision, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var draft = RevisionAuditEventFactory.CreateDeniedEvent(request, decision);
        if (draft is null)
            return AuditWriteResult.Rejected(decision.Outcome != AccessOutcome.Deny
                ? AuditRejectionCode.OutcomeNotAllowed : AuditRejectionCode.UnknownEventType);

        try
        {
            var context = contextProvider.GetContext();
            if (context is not AuditMappingResult<AuditContext>.Success created)
                return AuditWriteResult.Rejected(context is AuditMappingResult<AuditContext>.Failure failure
                    ? failure.Reason : AuditRejectionCode.InvalidContext);
            return await auditWriter.WriteAsync(draft, created.Value, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Convert provider failures; never propagate their potentially sensitive messages to logs/HTTP.
            return AuditWriteResult.Unavailable();
        }
    }
}
