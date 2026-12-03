using Platform.Authoring.Domain;

namespace Platform.Authoring.Application;

/// <summary>
/// Storage port for drafts. Expected failures (missing draft, duplicate id, stale save, unreadable stored data)
/// come back as results with a stable error code; the port does not throw for them.
/// </summary>
public interface IDraftRepository
{
    /// <summary>The draft, or NOT_FOUND when there is none. A stored row that is not a valid draft is a failure with its own code.</summary>
    Task<AuthoringResult<LabDraft>> GetAsync(Guid id, CancellationToken ct = default);

    /// <summary>Stores a new draft. An existing id is never reassigned: fails with CONFLICT.</summary>
    Task<AuthoringResult> AddAsync(LabDraft draft, CancellationToken ct = default);

    /// <summary>
    /// Stores a changed draft only if the stored version is still <paramref name="previousVersion"/>;
    /// otherwise fails with CONFLICT (or NOT_FOUND when the draft is gone) so a stale write never overwrites newer work.
    /// </summary>
    Task<AuthoringResult> SaveAsync(LabDraft draft, int previousVersion, CancellationToken ct = default);

    //returns drafts belonging to the specified owner
    Task<AuthoringResult<IReadOnlyList<LabDraft>>> ListByOwnerAsync(Guid ownerId, CancellationToken ct = default);
}
