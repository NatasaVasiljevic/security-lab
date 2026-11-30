using Microsoft.EntityFrameworkCore;
using Platform.Audit.Application;
using Platform.Audit.Contracts;
using Platform.Audit.Domain;

namespace Platform.Audit.Infrastructure.Persistence;

internal sealed class PostgresAuditEventStore(AuditDbContext context) : IAuditEventStore
{
    public Task<AuditAppendStatus> AppendAsync(AuditEvent record, CancellationToken cancellationToken = default) =>
        ExecuteAsync(() => AppendCoreAsync(record, cancellationToken), AuditAppendStatus.Unavailable, cancellationToken);

    public Task<AuditEventReadResult> FindAsync(Guid id, CancellationToken cancellationToken = default) =>
        ExecuteAsync(() => FindCoreAsync(id, cancellationToken),
            (AuditEventReadResult)new AuditEventReadResult.Unavailable(), cancellationToken);

    private static async Task<T> ExecuteAsync<T>(Func<Task<T>> operation, T unavailable, CancellationToken cancellationToken)
    {
        try { return await operation(); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (System.Data.Common.DbException) { return unavailable; }
        catch (InvalidOperationException) { return unavailable; }
    }

    private async Task<AuditAppendStatus> AppendCoreAsync(
        AuditEvent record, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (record is null) return AuditAppendStatus.Invalid;
        var draft = new AuditEventDraft(record.EventType, record.Outcome, record.CourseId,
            record.ResourceType is null ? null : new AuditResourceRef(record.ResourceType, record.ResourceId!),
            record.Details, record.Id);
        if (record.SchemaVersion != AuditEventCatalog.SchemaVersion
            || new AuditDraftValidator().Validate(draft,
                new AuditContext(new AuditActor(record.ActorKind, record.ActorId), record.CorrelationId))
                != AuditRejectionCode.None)
            return AuditAppendStatus.Invalid;

        var row = AuditEventRow.FromDomain(record);
        // ON CONFLICT keeps a retry from aborting the caller's PostgreSQL transaction.
        var inserted = await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO audit.audit_events
                (id, occurred_at, actor_kind, actor_id, event_type, outcome, course_id,
                 resource_type, resource_id, correlation_id, details, schema_version)
            VALUES
                ({row.Id}, {row.OccurredAt}, {row.ActorKind.ToString()}, {row.ActorId},
                 {row.EventType}, {row.Outcome.ToString()}, {row.CourseId}, {row.ResourceType},
                 {row.ResourceId}, {row.CorrelationId}, CAST({row.DetailsJson} AS jsonb), {row.SchemaVersion})
            ON CONFLICT (id) DO NOTHING
            """, cancellationToken);

        if (inserted == 1)
            return AuditAppendStatus.Appended;

        var existing = await FindAsync(record.Id, cancellationToken);
        return existing switch
        {
            AuditEventReadResult.Found found => found.Event.HasSameContentAs(record)
                ? AuditAppendStatus.AlreadyPresent : AuditAppendStatus.Conflict,
            _ => AuditAppendStatus.Unavailable
        };
    }

    private async Task<AuditEventReadResult> FindCoreAsync(Guid id, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var row = await context.Events.AsNoTracking()
            .SingleOrDefaultAsync(record => record.Id == id, cancellationToken);
        if (row is null) return new AuditEventReadResult.NotFound();
        return row.ToDomain() is AuditEventResult.Success success
            ? new AuditEventReadResult.Found(success.Event)
            : new AuditEventReadResult.Unavailable();
    }
}
