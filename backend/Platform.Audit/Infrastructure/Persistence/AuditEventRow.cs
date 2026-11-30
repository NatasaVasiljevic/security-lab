using System.Text.Json;
using Platform.Audit.Application;
using Platform.Audit.Contracts;
using Platform.Audit.Domain;

namespace Platform.Audit.Infrastructure.Persistence;

/// <summary>Persistence representation; the domain remains independent of EF Core.</summary>
internal sealed class AuditEventRow
{
    public Guid Id { get; private set; }
    public DateTimeOffset OccurredAt { get; private set; }
    public AuditActorKind ActorKind { get; private set; }
    public Guid? ActorId { get; private set; }
    public string EventType { get; private set; } = null!;
    public AuditOutcome Outcome { get; private set; }
    public Guid? CourseId { get; private set; }
    public string? ResourceType { get; private set; }
    public string? ResourceId { get; private set; }
    public string CorrelationId { get; private set; } = null!;
    public string DetailsJson { get; private set; } = "{}";
    public int SchemaVersion { get; private set; }

    public static AuditEventRow FromDomain(AuditEvent record)
    {
        return new AuditEventRow
        {
            Id = record.Id,
            OccurredAt = record.OccurredAt,
            ActorKind = record.ActorKind,
            ActorId = record.ActorId,
            EventType = record.EventType,
            Outcome = record.Outcome,
            CourseId = record.CourseId,
            ResourceType = record.ResourceType,
            ResourceId = record.ResourceId,
            CorrelationId = record.CorrelationId,
            DetailsJson = JsonSerializer.Serialize(record.Details),
            SchemaVersion = record.SchemaVersion
        };
    }

    public AuditEventResult ToDomain()
    {
        Dictionary<string, string>? details;
        try
        {
            if (DetailsJson is null)
                return new AuditEventResult.Failure(AuditRejectionCode.InvalidDetailValue);
            details = JsonSerializer.Deserialize<Dictionary<string, string>>(DetailsJson);
        }
        catch (JsonException)
        {
            return new AuditEventResult.Failure(AuditRejectionCode.InvalidDetailValue);
        }

        if (details is null || details.Values.Any(value => value is null))
            return new AuditEventResult.Failure(AuditRejectionCode.InvalidDetailValue);
        if ((ResourceType is null) != (ResourceId is null))
            return new AuditEventResult.Failure(AuditRejectionCode.InvalidResource);

        var resource = ResourceType is null ? null : new AuditResourceRef(ResourceType, ResourceId!);
        var draft = new AuditEventDraft(EventType, Outcome, CourseId, resource, details, Id);
        var context = new AuditContext(new AuditActor(ActorKind, ActorId), CorrelationId);
        var creation = AuditEvent.Create(Id, OccurredAt, draft, context, SchemaVersion);
        if (creation is AuditEventResult.Failure) return creation;
        var rejection = new AuditDraftValidator().Validate(draft, context);
        if (rejection != AuditRejectionCode.None)
            return new AuditEventResult.Failure(rejection);
        if (SchemaVersion != AuditEventCatalog.SchemaVersion)
            return new AuditEventResult.Failure(AuditRejectionCode.InvalidContext);

        return creation;
    }
}
