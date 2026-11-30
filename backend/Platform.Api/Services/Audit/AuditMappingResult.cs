using Platform.Audit.Contracts;

namespace Platform.Api.Services.Audit;

/// <summary>
/// Host-side mapping result, following the Success/Failure records used by the revision domain.
/// Success means a value was prepared; it does not mean an audit event was persisted.
/// </summary>
public abstract record AuditMappingResult<T> where T : class
{
    private AuditMappingResult() { }

    public sealed record Success(T Value) : AuditMappingResult<T>;
    public sealed record Failure(AuditRejectionCode Reason) : AuditMappingResult<T>;
}
