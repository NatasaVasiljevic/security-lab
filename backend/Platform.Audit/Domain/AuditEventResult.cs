using Platform.Audit.Contracts;

namespace Platform.Audit.Domain;

/// <summary>
/// Result of <see cref="AuditEvent.Create"/> (#323, #336). A failure carries only a stable
/// code, never the rejected value. Success means the record was built, not that it is stored.
/// </summary>
internal abstract record AuditEventResult
{
    private AuditEventResult() { }

    public sealed record Success(AuditEvent Event) : AuditEventResult;

    public sealed record Failure(AuditRejectionCode Reason) : AuditEventResult;
}
