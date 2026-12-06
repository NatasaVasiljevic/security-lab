using Platform.Competencies.Contracts;
using Platform.Competencies.Domain;

namespace Platform.Api.Modules.Competencies;

// Call only with the user ID produced by Prg04SessionIdentity (not an HTTP field).
// All reads/writes of competency links happen after the concrete laboratory guard.
public sealed class CompetencyLinkService(
    CompetencyLinkAccess access,
    Func<ICompetencyCatalog?> resolveCatalog,
    Func<ILaboratoryCompetencyStore?> resolveStore)
{
    public Task<CompetencyOperationResult> ReadAsync(Guid userId, Guid laboratoryId, CancellationToken ct) =>
        CompetencyOperationResult.RunAsync(() => ReadCoreAsync(userId, laboratoryId, ct), ct);

    public Task<CompetencyOperationResult> ChangeAsync(
        Guid userId, Guid laboratoryId, Guid competencyId, bool add, CancellationToken ct) =>
        CompetencyOperationResult.RunAsync(() => ChangeCoreAsync(userId, laboratoryId, competencyId, add, ct), ct);

    private async Task<CompetencyOperationResult> ReadCoreAsync(Guid userId, Guid laboratoryId, CancellationToken ct)
    {
        var guard = await access.AuthorizeAsync(userId, laboratoryId, edit: false, ct);
        if (guard.Status != CompetencyOperationStatus.Ok) return guard;
        var store = resolveStore();
        if (store is null)
            return new(CompetencyOperationStatus.StorageUnavailable);

        var result = await store.GetForLaboratoryAsync(laboratoryId, ct);
        if (result.Status != CompetencyResultStatus.Ok)
            return StorageFailure(result.Status);
        if (result.Value is not { } competencies)
            return new(CompetencyOperationStatus.DependencyUnavailable);

        return new(CompetencyOperationStatus.Ok)
        {
            Competencies = competencies,
            LaboratoryTitle = guard.LaboratoryTitle,
            CanManage = await access.CanManageAsync(userId, laboratoryId, ct)
        };
    }

    private async Task<CompetencyOperationResult> ChangeCoreAsync(
        Guid userId, Guid laboratoryId, Guid competencyId, bool add, CancellationToken ct)
    {
        var guard = await access.AuthorizeAsync(userId, laboratoryId, edit: true, ct);
        if (guard.Status != CompetencyOperationStatus.Ok) return guard;
        if (competencyId == Guid.Empty)
            return new(CompetencyOperationStatus.InvalidCompetencyId);

        var catalog = resolveCatalog();
        var store = resolveStore();
        if (catalog is null || store is null)
            return new(CompetencyOperationStatus.StorageUnavailable);

        // The catalog is deliberately tiny and immutable in this PRG-04 increment.
        // Reuse its existing contract; no change to its interface or other consumers.
        var competencies = await catalog.ListAsync(ct);
        if (competencies is null)
            return new(CompetencyOperationStatus.DependencyUnavailable);
        if (!competencies.Any(x => x.Id == competencyId))
            return new(CompetencyOperationStatus.CompetencyNotFound);

        var result = add
            ? await store.AddAsync(laboratoryId, competencyId, ct)
            : await store.RemoveAsync(laboratoryId, competencyId, ct);
        if (result.Status != CompetencyResultStatus.Ok)
            return StorageFailure(result.Status);

        return new(add && result.Value ? CompetencyOperationStatus.Created : CompetencyOperationStatus.NoContent);
    }

    private static CompetencyOperationResult StorageFailure(CompetencyResultStatus status) => new(status switch
    {
        CompetencyResultStatus.InvalidLaboratoryId => CompetencyOperationStatus.InvalidLaboratoryId,
        CompetencyResultStatus.InvalidCompetencyId => CompetencyOperationStatus.InvalidCompetencyId,
        CompetencyResultStatus.CompetencyNotFound => CompetencyOperationStatus.CompetencyNotFound,
        _ => CompetencyOperationStatus.StorageUnavailable
    });
}

