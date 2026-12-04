using System.Collections.Concurrent;
using Platform.Audit.Contracts;

// IDN-11 TIM 09
namespace Platform.Tests.SessionSecurity.TestDoubles;

/// <summary>
/// Stands in for the Audit module (Team 12): keeps every draft and context it receives, then
/// returns the configured result. A failure of the Audit module is simulated with a result that is
/// not recorded (#323). A cancelled token is honoured before anything is recorded.
/// </summary>
public sealed class RecordingTrustedAuditWriter(AuditWriteResult? result = null)
    : ITrustedAuditWriter
{
    public static readonly Guid RecordedEventId = Guid.Parse("66666666-6666-6666-6666-666666666666");

    private readonly ConcurrentQueue<(AuditEventDraft Draft, AuditContext Context)> writes = new();

    public IReadOnlyList<(AuditEventDraft Draft, AuditContext Context)> Writes => writes.ToArray();

    public ValueTask<AuditWriteResult> WriteAsync(
        AuditEventDraft draft,
        AuditContext context,
        CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return ValueTask.FromResult(AuditWriteResult.Unavailable());
        }

        writes.Enqueue((draft, context));
        return ValueTask.FromResult(result ?? AuditWriteResult.Recorded(RecordedEventId));
    }
}
