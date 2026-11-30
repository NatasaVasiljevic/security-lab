using Platform.Authoring.Domain;

namespace Platform.Authoring.Application;

/// <summary>
/// Use cases for AUT-01 (create and edit drafts) and AUT-06 (create a draft from a template).
/// Every use case authorises first, on the server, before touching any data.
/// </summary>
public sealed class DraftService(
    IDraftRepository drafts,
    ITemplateRepository templates,
    IAuthoringAccess access,
    Func<Guid>? newId = null)
{
    private readonly Func<Guid> _newId = newId ?? (() => Guid.NewGuid());

    public async Task<AuthoringResult<LabDraft>> CreateDraftAsync(
    Guid actorId, LabContent content, CancellationToken ct = default)
    {
        if (actorId == Guid.Empty || !access.IsAllowed(actorId, AuthoringAction.CreateDraft, null))
        {
            return new AuthoringResult<LabDraft>.Failure(AuthoringErrorCodes.Forbidden);
        }

        //the server assigns the draft identity and authenticated owner
        var draft = LabDraft.Create(_newId(), actorId, content);
        await drafts.AddAsync(draft, ct);

        return new AuthoringResult<LabDraft>.Success(draft);
    }

    //returns an expected failure instead of throwing for denied/missing drafts
    public async Task<AuthoringResult<LabDraft>> GetDraftAsync(Guid actorId, Guid draftId, CancellationToken ct = default)
    {
        if(actorId == Guid.Empty || !access.IsAllowed(actorId, AuthoringAction.ReadDraft, draftId))
        {
            return new AuthoringResult<LabDraft>.Failure(AuthoringErrorCodes.Forbidden);
        }

        var draft = await drafts.GetAsync(draftId, ct);

        //foreign and missing drafts produce the same result
        if(draft is null || draft.OwnerId != actorId)
        {
            return new AuthoringResult<LabDraft>.Failure(AuthoringErrorCodes.NotFound);
        }

        return new AuthoringResult<LabDraft>.Success(draft);
    }

    //returns drafts belonging to the authenticated author
    public async Task<AuthoringResult<IReadOnlyList<LabDraft>>> ListDraftAsync(Guid actorId, CancellationToken ct = default)
    {
        if (actorId == Guid.Empty || !access.IsAllowed(actorId, AuthoringAction.ListDrafts, null))
        {
            return new AuthoringResult<IReadOnlyList<LabDraft>>.Failure(AuthoringErrorCodes.Forbidden);
        }

        //the owner filter comes from the authenticated caller
        var items = await drafts.ListByOwnerAsync(actorId, ct);
        return new AuthoringResult<IReadOnlyList<LabDraft>>.Success(items);
    }


    /// <summary>
    /// Edits a draft. <paramref name="expectedVersion"/> is the version the caller last saw.
    /// A draft the actor may not edit gives FORBIDDEN whether or not it exists.
    /// </summary>
    /// <exception cref="DomainRuleException">FORBIDDEN, NOT_FOUND, CONFLICT or DRAFT_NOT_EDITABLE.</exception>
        public async Task<AuthoringResult<LabDraft>> EditDraftAsync(
        Guid actorId, Guid draftId, int expectedVersion, LabContent content, CancellationToken ct = default)
    {
        if (actorId == Guid.Empty || !access.IsAllowed(actorId, AuthoringAction.EditDraft, draftId))
        {
            return new AuthoringResult<LabDraft>.Failure(AuthoringErrorCodes.Forbidden);
        }

        var draft = await drafts.GetAsync(draftId, ct);

        if (draft is null || draft.OwnerId != actorId)
        {
            return new AuthoringResult<LabDraft>.Failure(AuthoringErrorCodes.NotFound);
        }

        try
        {
            var previousVersion = draft.Version;

            if (draft.Edit(content, expectedVersion))
            {
                await drafts.SaveAsync(draft, previousVersion, ct);
            }

            return new AuthoringResult<LabDraft>.Success(draft);
        }
        catch (DomainRuleException ex)
        {
            //temporary bridge until the domain and repository return results
            return new AuthoringResult<LabDraft>.Failure(ex.Code);
        }
    }

    /// <summary>Creates an independent draft from a template. The template is never modified.</summary>
    /// <exception cref="DomainRuleException">FORBIDDEN or NOT_FOUND.</exception>
    public async Task<LabDraft> CreateDraftFromTemplateAsync(Guid actorId, Guid templateId, CancellationToken ct = default)
    {
        Authorize(actorId, AuthoringAction.CreateDraftFromTemplate, templateId);

        var template = await templates.GetAsync(templateId, ct) ?? throw new DomainRuleException(AuthoringErrorCodes.NotFound);
        var draft = template.CreateDraft(_newId(), actorId);
        await drafts.AddAsync(draft, ct);
        return draft;
    }

    private void Authorize(Guid actorId, AuthoringAction action, Guid? resourceId)
    {
        if (actorId == Guid.Empty || !access.IsAllowed(actorId, action, resourceId))
            throw new DomainRuleException(AuthoringErrorCodes.Forbidden);
    }
}
