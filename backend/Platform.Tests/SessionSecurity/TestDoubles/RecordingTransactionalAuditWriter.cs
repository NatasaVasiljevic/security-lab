using System.Collections.Concurrent;
using System.Data.Common;
using Platform.Audit.Contracts;

// IDN-11 TIM 09
namespace Platform.Tests.SessionSecurity.TestDoubles;

/// <summary>
/// Stands in for the transactional writer of the Audit module (Team 12, #485): keeps every draft with the
/// transaction it was written in, then returns the configured result.
/// </summary>
public sealed class RecordingTransactionalAuditWriter(AuditWriteResult? result = null)
    : ITransactionalAuditWriter
{
    private readonly ConcurrentQueue<(AuditEventDraft Draft, DbTransaction Transaction)> writes = new();

    public IReadOnlyList<(AuditEventDraft Draft, DbTransaction Transaction)> Writes => writes.ToArray();

    public ValueTask<AuditWriteResult> WriteAsync(
        AuditEventDraft draft,
        AuditContext context,
        DbTransaction transaction,
        CancellationToken cancellationToken = default)
    {
        writes.Enqueue((draft, transaction));
        return ValueTask.FromResult(result ?? AuditWriteResult.Recorded(RecordingTrustedAuditWriter.RecordedEventId));
    }
}
