using Platform.Access.Contracts;
using Platform.Access.Domain.Models;
using Platform.Access.Domain.Enums;
using Platform.Identity.Models.Audit;
using Platform.Audit.Contracts;
using Platform.Laboratories.Infrastructure.Persistence;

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
        if (cancellationToken.IsCancellationRequested)
        {
            await Task.FromCanceled(cancellationToken);
            return;
        }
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
        var operation = await WriteOperationAsync(request, decision, cancellationToken);
        if (operation is PersistenceResult<AuditWriteResult>.Success done)
            return done.Value;
        if (operation is PersistenceResult<AuditWriteResult>.Canceled && cancellationToken.IsCancellationRequested)
            return await Task.FromCanceled<AuditWriteResult>(cancellationToken);

        logger.LogWarning("REV-05 audit provider failed. CorrelationId: {CorrelationId}", decision.CorrelationId);
        return AuditWriteResult.Unavailable();
    }

    /// <summary>Reports provider completion and cancellation without changing the public Audit contract.</summary>
    public Task<PersistenceResult<AuditWriteResult>> WriteOperationAsync(
        AccessRequest request, AccessDecision decision, CancellationToken cancellationToken = default) =>
        PersistenceOperation.RunAsync(() => WriteCoreAsync(request, decision, cancellationToken), cancellationToken);

    private async Task<AuditWriteResult> WriteCoreAsync(
        AccessRequest request, AccessDecision decision, CancellationToken cancellationToken)
    {
        var draft = RevisionAuditEventFactory.CreateDeniedEvent(request, decision);
        if (draft is null)
            return AuditWriteResult.Rejected(decision.Outcome != AccessOutcome.Deny
                ? AuditRejectionCode.OutcomeNotAllowed : AuditRejectionCode.UnknownEventType);

        var context = contextProvider.GetContext();
        if (context is not AuditMappingResult<AuditContext>.Success created)
            return AuditWriteResult.Rejected(context is AuditMappingResult<AuditContext>.Failure failure
                ? failure.Reason : AuditRejectionCode.InvalidContext);
        return await auditWriter.WriteAsync(draft, created.Value, cancellationToken);
    }
}
