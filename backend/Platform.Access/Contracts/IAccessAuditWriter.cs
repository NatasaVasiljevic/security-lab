using Microsoft.Extensions.Logging;
using Platform.Access.Domain.Models;

namespace Platform.Access.Contracts;

public static class AccessAuditEventIds
{
    public const string DeniedEventType = "access.denied";

    public static readonly EventId Lost = new(6102, "access.audit.lost");
}

public enum AccessAuditWriteOutcome
{
    Failed,
    Recorded,
    Skipped,
    InvalidSubjectId,
    Rejected,
    Unavailable
}

public interface IAccessAuditWriter
{
    ValueTask WriteAsync(
        AccessRequest request,
        AccessDecision decision,
        CancellationToken cancellationToken = default);

    async ValueTask<AccessAuditWriteOutcome> WriteResultAsync(
        AccessRequest request,
        AccessDecision decision,
        CancellationToken cancellationToken = default)
    {
        await WriteAsync(request, decision, cancellationToken).ConfigureAwait(false);
        return AccessAuditWriteOutcome.Recorded;
    }
}
