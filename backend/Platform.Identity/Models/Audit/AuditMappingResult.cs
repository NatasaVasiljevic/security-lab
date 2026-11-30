using Platform.Audit.Contracts;

namespace Platform.Identity.Models.Audit;

/// <summary>
/// Audit mapping result shared by Identity producers and API adapters, following revision Success/Failure records.
/// Success means a value was prepared; it does not mean an audit event was persisted.
/// </summary>
public abstract record AuditMappingResult<T> where T : class
{
    private AuditMappingResult() { }

    public sealed record Success(T Value) : AuditMappingResult<T>;
    public sealed record Failure(AuditRejectionCode Reason) : AuditMappingResult<T>;
}
