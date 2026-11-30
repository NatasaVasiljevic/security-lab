using Microsoft.Extensions.Logging;
using Platform.Access.Contracts;
using Platform.Access.Domain.Models;

namespace Platform.Access.Application.Services;

internal static class AccessAudit
{
    public static async Task WriteAsync(
        IAccessAuditWriter writer,
        AccessRequest request,
        AccessDecision decision,
        TimeSpan timeout,
        ILogger logger)
    {
        var write = await AccessOperation.RunAsync(
            token => writer.WriteResultAsync(request, decision, token), timeout).ConfigureAwait(false);

        var status = write.Error?.Code switch
        {
            AccessErrorCode.Timeout => "timeout",
            not null => "failed",
            _ => FailureStatus(write.Value)
        };
        if (status is not null)
        {
            LogLost(logger, status, decision.CorrelationId);
        }
    }

    private static string? FailureStatus(AccessAuditWriteOutcome outcome) => outcome switch
    {
        AccessAuditWriteOutcome.Recorded or AccessAuditWriteOutcome.Skipped => null,
        AccessAuditWriteOutcome.InvalidSubjectId => "invalid_subject_id",
        AccessAuditWriteOutcome.Rejected => "Rejected",
        AccessAuditWriteOutcome.Unavailable => "Unavailable",
        _ => "failed"
    };

    private static void LogLost(ILogger logger, string status, string correlationId) =>
        logger.LogError(
            AccessAuditEventIds.Lost,
            "Access denial audit was not saved. EventType: {EventType}, Status: {Status}, CorrelationId: {CorrelationId}",
            AccessAuditEventIds.DeniedEventType, status, correlationId);
}
