using Platform.Authoring.Domain;

namespace Platform.Authoring.Application;

/// <summary>
/// Use cases for AUT-01 (create and edit drafts) and AUT-06 (create a draft from a template).
/// Every use case authorises first, on the server, before touching any data.
/// Expected failures are returned as <see cref="AuthoringResult{T}"/>; nothing here throws for them.
/// </summary>
public sealed class DraftService(
    IDraftRepository drafts,
    ITemplateRepository templates,
    IAuthoringAccess access,
    ILaboratoryDirectory laboratories,
    Func<Guid>? newId = null)
{
    private readonly Func<Guid> _newId = newId ?? (() => Guid.NewGuid());

    /// <summary>
    /// Creates a draft for the laboratory <paramref name="labId"/>, which must already exist in LAB and be one the actor
    /// may author. Fails with FORBIDDEN, INVALID_ID, LABORATORY_NOT_FOUND or CONFLICT (the laboratory already has a draft).
    /// </summary>
    public async Task<AuthoringResult<LabDraft>> CreateDraftAsync(
        Guid actorId, Guid labId, LabContent content, CancellationToken ct = default)
    {
        if (actorId == Guid.Empty || !access.IsAllowed(actorId, AuthoringAction.CreateDraft, null))
        {
            return new AuthoringResult<LabDraft>.Failure(AuthoringErrorCodes.Forbidden);
        }

        var known = await CheckLaboratoryAsync(actorId, labId, ct);
        if (known is AuthoringResult.Failure knownFailure)
        {
            return new AuthoringResult<LabDraft>.Failure(knownFailure.code);
        }

        //the server assigns the draft identity and authenticated owner; the lab id is the laboratory's own id
        var created = LabDraft.Create(_newId(), actorId, content, labId: labId);
        return await StoreNewAsync(created, ct);
    }

    //returns an expected failure instead of throwing for denied/missing drafts
    public async Task<AuthoringResult<LabDraft>> GetDraftAsync(Guid actorId, Guid draftId, CancellationToken ct = default)
    {
        if (actorId == Guid.Empty || !access.IsAllowed(actorId, AuthoringAction.ReadDraft, draftId))
        {
            return new AuthoringResult<LabDraft>.Failure(AuthoringErrorCodes.Forbidden);
        }

        var found = await drafts.GetAsync(draftId, ct);
        if (found is not AuthoringResult<LabDraft>.Success { value: var draft }) return found;

        //foreign and missing drafts produce the same result
        if (draft.OwnerId != actorId)
        {
            return new AuthoringResult<LabDraft>.Failure(AuthoringErrorCodes.NotFound);
        }

        return found;
    }

    //returns drafts belonging to the authenticated author
    public async Task<AuthoringResult<IReadOnlyList<LabDraft>>> ListDraftAsync(Guid actorId, CancellationToken ct = default)
    {
        if (actorId == Guid.Empty || !access.IsAllowed(actorId, AuthoringAction.ListDrafts, null))
        {
            return new AuthoringResult<IReadOnlyList<LabDraft>>.Failure(AuthoringErrorCodes.Forbidden);
        }

        //the owner filter comes from the authenticated caller
        return await drafts.ListByOwnerAsync(actorId, ct);
    }

    /// <summary>
    /// Edits a draft. <paramref name="expectedVersion"/> is the version the caller last saw.
    /// A draft the actor may not edit gives FORBIDDEN whether or not it exists.
    /// Fails with FORBIDDEN, NOT_FOUND, CONFLICT or DRAFT_NOT_EDITABLE.
    /// </summary>
    public async Task<AuthoringResult<LabDraft>> EditDraftAsync(
        Guid actorId, Guid draftId, int expectedVersion, LabContent content, CancellationToken ct = default)
    {
        if (actorId == Guid.Empty || !access.IsAllowed(actorId, AuthoringAction.EditDraft, draftId))
        {
            return new AuthoringResult<LabDraft>.Failure(AuthoringErrorCodes.Forbidden);
        }

        var found = await drafts.GetAsync(draftId, ct);
        if (found is not AuthoringResult<LabDraft>.Success { value: var draft }) return found;

        if (draft.OwnerId != actorId)
        {
            return new AuthoringResult<LabDraft>.Failure(AuthoringErrorCodes.NotFound);
        }

        var previousVersion = draft.Version;

        var edited = draft.Edit(content, expectedVersion);
        if (edited is AuthoringResult<bool>.Failure editFailure)
        {
            return new AuthoringResult<LabDraft>.Failure(editFailure.code);
        }

        if (edited is AuthoringResult<bool>.Success { value: true })
        {
            var saved = await drafts.SaveAsync(draft, previousVersion, ct);
            if (saved is AuthoringResult.Failure saveFailure)
            {
                return new AuthoringResult<LabDraft>.Failure(saveFailure.code);
            }
        }

        return found;
    }

    /// <summary>
    /// Creates an independent draft from a template for the laboratory <paramref name="labId"/>. The template is never modified.
    /// Fails with FORBIDDEN, NOT_FOUND (template), INVALID_ID, LABORATORY_NOT_FOUND or CONFLICT.
    /// </summary>
    public async Task<AuthoringResult<LabDraft>> CreateDraftFromTemplateAsync(Guid actorId, Guid templateId, Guid labId, CancellationToken ct = default)
    {
        if (actorId == Guid.Empty || !access.IsAllowed(actorId, AuthoringAction.CreateDraftFromTemplate, templateId))
        {
            return new AuthoringResult<LabDraft>.Failure(AuthoringErrorCodes.Forbidden);
        }

        var template = await templates.GetAsync(templateId, ct);
        if (template is null)
        {
            return new AuthoringResult<LabDraft>.Failure(AuthoringErrorCodes.NotFound);
        }

        var known = await CheckLaboratoryAsync(actorId, labId, ct);
        if (known is AuthoringResult.Failure knownFailure)
        {
            return new AuthoringResult<LabDraft>.Failure(knownFailure.code);
        }

        var created = template.CreateDraft(_newId(), actorId, labId);
        return await StoreNewAsync(created, ct);
    }

    //the lab id must be a real id of a laboratory the actor may author; anything else is the same LABORATORY_NOT_FOUND
    private async Task<AuthoringResult> CheckLaboratoryAsync(Guid actorId, Guid labId, CancellationToken ct)
    {
        if (labId == Guid.Empty) return new AuthoringResult.Failure(AuthoringErrorCodes.InvalidId);

        return await laboratories.CanAuthorAsync(actorId, labId, ct)
            ? new AuthoringResult.Success()
            : new AuthoringResult.Failure(AuthoringErrorCodes.LaboratoryNotFound);
    }

    //stores a freshly created draft; a failed creation or a failed store is returned as it is
    private async Task<AuthoringResult<LabDraft>> StoreNewAsync(AuthoringResult<LabDraft> created, CancellationToken ct)
    {
        if (created is not AuthoringResult<LabDraft>.Success { value: var draft }) return created;

        var stored = await drafts.AddAsync(draft, ct);
        if (stored is AuthoringResult.Failure storeFailure)
        {
            return new AuthoringResult<LabDraft>.Failure(storeFailure.code);
        }

        return created;
    }
}
