using Platform.Authoring.Domain;

namespace Platform.Authoring.Application;

/// <summary>Lists the templates an author can start from (AUT-06). Read-only: nothing here can change a template.</summary>
public sealed class TemplateCatalogService(ITemplateRepository templates, IAuthoringAccess access)
{
    /// <returns>The templates, or a failure with FORBIDDEN.</returns>
    public async Task<AuthoringResult<IReadOnlyList<LabTemplate>>> ListAsync(Guid actorId, CancellationToken ct = default)
    {
        if (actorId == Guid.Empty || !access.IsAllowed(actorId, AuthoringAction.ListTemplates, null))
            return new AuthoringResult<IReadOnlyList<LabTemplate>>.Failure(AuthoringErrorCodes.Forbidden);

        var items = await templates.ListAsync(ct);
        return new AuthoringResult<IReadOnlyList<LabTemplate>>.Success(items);
    }
}
