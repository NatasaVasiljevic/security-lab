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

        if (write.Error is { } error)
        {
            AccessAuditLog.ReportFailure(logger, error.Code, decision.CorrelationId);
            return;
        }

        AccessAuditLog.ReportOutcome(logger, write.Value, decision.CorrelationId);
    }
}
