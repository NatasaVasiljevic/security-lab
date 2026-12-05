using Platform.Audit.Contracts;

namespace Platform.Audit.Correlation;

internal sealed class CorrelationContext : ICorrelationContext
{
    public string? CorrelationId { get; private set; }

    public bool TryAssign(string correlationId)
    {
        if (string.IsNullOrWhiteSpace(correlationId) || CorrelationId is not null)
            return false;

        CorrelationId = correlationId;
        return true;
    }

    public static string NewId() => Guid.NewGuid().ToString("N");
}
