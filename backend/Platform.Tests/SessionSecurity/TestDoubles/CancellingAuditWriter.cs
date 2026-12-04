using Platform.SessionSecurity.Contracts;

// IDN-11 TIM 09
namespace Platform.Tests.SessionSecurity.TestDoubles;

/// <summary>
/// Simulates a request that is cancelled while its audit record is written: the write cancels
/// <see cref="Source"/> and reports a failed write, as every audit adapter does for a cancelled call (#323).
/// </summary>
public sealed class CancellingAuditWriter : ISessionSecurityAuditWriter
{
    public CancellationTokenSource Source { get; } = new();

    public int Attempts { get; private set; }

    public ValueTask<bool> TryWriteAsync(
        SessionSecurityAuditEntry entry,
        CancellationToken cancellationToken = default)
    {
        Attempts++;
        Source.Cancel();
        return ValueTask.FromResult(false);
    }
}
