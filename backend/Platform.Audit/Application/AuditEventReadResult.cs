using Platform.Audit.Domain;

namespace Platform.Audit.Application;

internal abstract record AuditEventReadResult
{
    private AuditEventReadResult() { }

    public sealed record Found(AuditEvent Event) : AuditEventReadResult;
    public sealed record NotFound : AuditEventReadResult;
    public sealed record Unavailable : AuditEventReadResult;
}
