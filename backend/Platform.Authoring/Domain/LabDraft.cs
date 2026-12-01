namespace Platform.Authoring.Domain;

/// <summary>
/// A laboratory working copy (AUT-01). Attempts never point at a draft: they are bound to an
/// immutable published revision (REV-03), so editing a draft cannot affect an attempt.
/// </summary>
public sealed class LabDraft
{
    public Guid Id { get; private init; }
    public Guid OwnerId { get; private init; }

    /// <summary>
    /// Stable identity of the laboratory this draft is the working copy of (KT2). It is created once, with the draft
    /// (or the template copy), and never changes: edits, status changes and saves keep it. Revisions, publication and
    /// visibility refer to the laboratory by this id, so it must not be reused for another draft.
    /// </summary>
    public Guid LabId { get; private init; }

    /// <summary>Set when the draft was copied from a template (AUT-06); the template itself is never touched.</summary>
    public Guid? SourceTemplateId { get; private init; }

    public DraftStatus Status { get; private set; }
    public LabContent Content { get; private set; } = null!;

    /// <summary>Starts at 1 and grows on every real change; used to detect concurrent edits.</summary>
    public int Version { get; private set; }

    private LabDraft() { }

    /// <returns>The draft, or a failure with INVALID_ID for an empty draft, owner, source-template or lab id.</returns>
    public static AuthoringResult<LabDraft> Create(Guid id, Guid ownerId, LabContent content, Guid? sourceTemplateId = null, Guid? labId = null)
    {
        if (id == Guid.Empty || ownerId == Guid.Empty || sourceTemplateId == Guid.Empty || labId == Guid.Empty)
            return new AuthoringResult<LabDraft>.Failure(AuthoringErrorCodes.InvalidId);

        return new AuthoringResult<LabDraft>.Success(new LabDraft
        {
            Id = id,
            OwnerId = ownerId,
            LabId = labId ?? Guid.NewGuid(),
            SourceTemplateId = sourceTemplateId,
            Status = DraftStatus.Draft,
            Content = content,
            Version = 1,
        });
    }

    /// <summary>Rebuilds a stored draft. Intended for persistence adapters and tests; applies the same checks as <see cref="Create"/>.</summary>
    /// <returns>The draft, or a failure with INVALID_ID (including an empty lab id) or INVALID_VERSION.</returns>
    public static AuthoringResult<LabDraft> Rehydrate(Guid id, Guid ownerId, Guid? sourceTemplateId, DraftStatus status, LabContent content, int version, Guid labId)
    {
        var created = Create(id, ownerId, content, sourceTemplateId, labId);
        if (created is not AuthoringResult<LabDraft>.Success { value: var draft }) return created;

        if (!Enum.IsDefined(status) || version < 1)
            return new AuthoringResult<LabDraft>.Failure(AuthoringErrorCodes.InvalidVersion);

        draft.Status = status;
        draft.Version = version;
        return created;
    }

    /// <summary>
    /// Replaces the content. Succeeds with false (and changes nothing) when the content is identical.
    /// Fails with DRAFT_NOT_EDITABLE when not in Draft, or CONFLICT when <paramref name="expectedVersion"/> is stale.
    /// </summary>
    public AuthoringResult<bool> Edit(LabContent content, int expectedVersion)
    {
        if (Status != DraftStatus.Draft) return new AuthoringResult<bool>.Failure(AuthoringErrorCodes.DraftNotEditable);
        if (expectedVersion != Version) return new AuthoringResult<bool>.Failure(AuthoringErrorCodes.Conflict);
        if (content == Content) return new AuthoringResult<bool>.Success(false);

        Content = content;
        Version++;
        return new AuthoringResult<bool>.Success(true);
    }
}
