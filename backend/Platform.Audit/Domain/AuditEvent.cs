using System.Collections.Frozen;
using Platform.Audit.Contracts;

namespace Platform.Audit.Domain;

/// <summary>
/// A stored audit record (AUD-01). Immutable once created: the module only appends new
/// records and never changes or deletes one (ADM-07). <see cref="Application.AuditDraftValidator"/>
/// checks the catalog rules first; this type guards the facts every record must satisfy,
/// whoever creates it. A broken rule is returned as a code, without the rejected value.
/// </summary>
internal sealed class AuditEvent
{
    private AuditEvent(
        Guid id,
        DateTimeOffset occurredAt,
        AuditActor actor,
        AuditEventDraft draft,
        string correlationId,
        int schemaVersion)
    {
        Id = id;
        OccurredAt = occurredAt;
        ActorKind = actor.Kind;
        ActorId = actor.Id;
        EventType = draft.EventType;
        Outcome = draft.Outcome;
        CourseId = draft.CourseId;
        ResourceType = draft.Resource?.Type;
        ResourceId = draft.Resource?.Id;
        CorrelationId = correlationId;
        SchemaVersion = schemaVersion;

        // Own copy: a later change to the caller's dictionary must not change the record.
        Details = draft.Details?.ToFrozenDictionary(StringComparer.Ordinal)
            ?? FrozenDictionary<string, string>.Empty;
    }

    public Guid Id { get; }

    /// <summary>Server time in UTC (OPS-09).</summary>
    public DateTimeOffset OccurredAt { get; }

    public AuditActorKind ActorKind { get; }

    public Guid? ActorId { get; }

    public string EventType { get; }

    public AuditOutcome Outcome { get; }

    public Guid? CourseId { get; }

    public string? ResourceType { get; }

    public string? ResourceId { get; }

    public string CorrelationId { get; }

    public IReadOnlyDictionary<string, string> Details { get; }

    /// <summary>Catalog schema version the event was validated against.</summary>
    public int SchemaVersion { get; }

    /// <summary>
    /// Builds a record, or returns the code of the first broken rule. The time and schema
    /// version do not come from the draft and have no code of their own, so they use
    /// <see cref="AuditRejectionCode.InvalidContext"/>.
    /// </summary>
    public static AuditEventResult Create(
        Guid id,
        DateTimeOffset occurredAt,
        AuditEventDraft? draft,
        AuditContext? context,
        int schemaVersion = AuditEventCatalog.SchemaVersion)
    {
        if (draft is null || context?.Actor is null)
            return new AuditEventResult.Failure(AuditRejectionCode.InvalidContext);

        if (id == Guid.Empty)
            return new AuditEventResult.Failure(AuditRejectionCode.EventIdConflict);

        if (occurredAt.Offset != TimeSpan.Zero)
            return new AuditEventResult.Failure(AuditRejectionCode.InvalidContext);

        if (string.IsNullOrWhiteSpace(draft.EventType))
            return new AuditEventResult.Failure(AuditRejectionCode.UnknownEventType);

        if (!Enum.IsDefined(draft.Outcome))
            return new AuditEventResult.Failure(AuditRejectionCode.OutcomeNotAllowed);

        if (draft.CourseId == Guid.Empty)
            return new AuditEventResult.Failure(AuditRejectionCode.CourseRequired);

        if (!HasValidActor(context.Actor))
            return new AuditEventResult.Failure(AuditRejectionCode.InvalidContext);

        if (string.IsNullOrWhiteSpace(context.CorrelationId))
            return new AuditEventResult.Failure(AuditRejectionCode.InvalidContext);

        if (schemaVersion < 1)
            return new AuditEventResult.Failure(AuditRejectionCode.InvalidContext);

        return new AuditEventResult.Success(
            new AuditEvent(id, occurredAt, context.Actor, draft, context.CorrelationId, schemaVersion));
    }

    /// <summary>
    /// True when <paramref name="other"/> describes the same event. The time is ignored:
    /// the server assigns it when the event is written, so a retry of the same event gets a
    /// new time. Used to tell a harmless retry from a conflicting reuse of an id.
    /// No event (null) is never the same event.
    /// </summary>
    public bool HasSameContentAs(AuditEvent? other)
    {
        return other is not null
            && Id == other.Id
            && ActorKind == other.ActorKind
            && ActorId == other.ActorId
            && string.Equals(EventType, other.EventType, StringComparison.Ordinal)
            && Outcome == other.Outcome
            && CourseId == other.CourseId
            && string.Equals(ResourceType, other.ResourceType, StringComparison.Ordinal)
            && string.Equals(ResourceId, other.ResourceId, StringComparison.Ordinal)
            && string.Equals(CorrelationId, other.CorrelationId, StringComparison.Ordinal)
            && SchemaVersion == other.SchemaVersion
            && HaveSameDetails(Details, other.Details);
    }

    private static bool HasValidActor(AuditActor actor) => actor.Kind switch
    {
        AuditActorKind.Anonymous => actor.Id is null,
        AuditActorKind.User or AuditActorKind.Service => actor.Id is Guid id && id != Guid.Empty,
        _ => false
    };

    private static bool HaveSameDetails(
        IReadOnlyDictionary<string, string> left,
        IReadOnlyDictionary<string, string> right) =>
        left.Count == right.Count
        && left.All(pair => right.TryGetValue(pair.Key, out var value)
            && string.Equals(pair.Value, value, StringComparison.Ordinal));
}
