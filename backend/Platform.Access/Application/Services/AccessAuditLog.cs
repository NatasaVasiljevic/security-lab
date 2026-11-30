using Microsoft.Extensions.Logging;
using Platform.Access.Contracts;
using Platform.Access.Domain.Enums;

namespace Platform.Access.Application.Services;

public static class AccessAuditLog
{
    public static void ReportOutcome(ILogger logger, AccessAuditWriteOutcome outcome, string correlationId)
    {
        var status = outcome switch
        {
            AccessAuditWriteOutcome.Recorded or AccessAuditWriteOutcome.Skipped => null,
            AccessAuditWriteOutcome.InvalidSubjectId => "invalid_subject_id",
            AccessAuditWriteOutcome.Rejected => "rejected",
            AccessAuditWriteOutcome.Unavailable => "unavailable",
            _ => "failed"
        };

        if (status is not null)
        {
            LogLost(logger, status, correlationId);
        }
    }

    internal static void ReportFailure(ILogger logger, AccessErrorCode error, string correlationId) =>
        LogLost(logger, error == AccessErrorCode.Timeout ? "timeout" : "failed", correlationId);

    private static void LogLost(ILogger logger, string status, string correlationId) =>
        logger.LogError(
            AccessAuditEventIds.Lost,
            "Access denial audit was not saved. EventType: {EventType}, Status: {Status}, CorrelationId: {CorrelationId}",
            AccessAuditEventIds.DeniedEventType, status, correlationId);
}
