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
        ILogger logger,
        DecisionTrace? trace = null)
    {
        var write = await AccessOperation.RunAsync(
            token => trace is null
                ? writer.WriteResultAsync(request, decision, token)
                : writer.WriteResultAsync(request, decision, trace, token), timeout).ConfigureAwait(false);

        if (write.Error is { } error)
        {
            AccessAuditLog.ReportFailure(logger, error.Code, decision.CorrelationId);
            return;
        }

        AccessAuditLog.ReportOutcome(logger, write.Value, decision.CorrelationId);
    }
}
