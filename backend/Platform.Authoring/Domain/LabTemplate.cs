namespace Platform.Authoring.Domain;

/// <summary>
/// A read-only starting point for a new task (AUT-06). Fully immutable: copying a template
/// produces an independent draft and cannot modify the source template.
/// </summary>
public sealed class LabTemplate
{
    public const int MaxNameLength = 80;

    public Guid Id { get; }
    public string Name { get; }
    public LabContent Content { get; }

    private LabTemplate(Guid id, string name, LabContent content)
    {
        Id = id;
        Name = name;
        Content = content;
    }

    /// <returns>The template, or a failure with INVALID_ID or INVALID_NAME.</returns>
    public static AuthoringResult<LabTemplate> Create(Guid id, string? name, LabContent content)
    {
        if (id == Guid.Empty) return new AuthoringResult<LabTemplate>.Failure(AuthoringErrorCodes.InvalidId);

        var cleanName = name?.Trim() ?? "";
        if (cleanName.Length == 0 || cleanName.Length > MaxNameLength || cleanName.Any(char.IsControl))
            return new AuthoringResult<LabTemplate>.Failure(AuthoringErrorCodes.InvalidName);

        return new AuthoringResult<LabTemplate>.Success(new LabTemplate(id, cleanName, content));
    }

    /// <summary>
    /// Creates a new draft from this template. The draft gets its own id; an identifier is never
    /// reused, so the template id is rejected as a draft id.
    /// </summary>
    /// <returns>The draft, or a failure with INVALID_ID.</returns>
    public AuthoringResult<LabDraft> CreateDraft(Guid newDraftId, Guid ownerId, Guid? labId = null)
    {
        if (newDraftId == Id) return new AuthoringResult<LabDraft>.Failure(AuthoringErrorCodes.InvalidId);
        return LabDraft.Create(newDraftId, ownerId, Content, sourceTemplateId: Id, labId: labId);
    }
}
