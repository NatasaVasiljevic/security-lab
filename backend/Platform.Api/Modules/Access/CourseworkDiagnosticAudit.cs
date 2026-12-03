namespace Platform.Api.Modules.Access;

internal static class CourseworkDiagnosticAudit
{
    internal static async ValueTask WriteAsync(ISecurityAudit writer, SecurityEvent entry, ILogger logger)
    {
        var status = await writer.WriteAsync(entry);
        if (status != AuditWriteStatus.Recorded)
        {
            logger.LogWarning(
                "Coursework diagnostic audit not recorded. Action: {Action}, Status: {AuditStatus}, CorrelationId: {CorrelationId}",
                entry.Action, status, entry.CorrelationId);
        }
    }
}
