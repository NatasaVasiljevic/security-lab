using Platform.Competencies.Contracts;

namespace Platform.Api.Modules.Competencies;

public sealed class CompetencyCatalogService(Func<ICompetencyCatalog?> resolveCatalog)
{
    public Task<CompetencyOperationResult> ListAsync(CancellationToken ct) =>
        CompetencyOperationResult.RunAsync(() => ListCoreAsync(ct), ct);

    private async Task<CompetencyOperationResult> ListCoreAsync(CancellationToken ct)
    {
        var catalog = resolveCatalog();
        if (catalog is null)
            return new(CompetencyOperationStatus.StorageUnavailable);

        var competencies = await catalog.ListAsync(ct);
        return competencies is null
            ? new(CompetencyOperationStatus.DependencyUnavailable)
            : new(CompetencyOperationStatus.Ok) { Competencies = competencies };
    }
}
