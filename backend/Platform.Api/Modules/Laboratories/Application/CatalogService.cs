
using Platform.Api.Modules.Laboratories.Api;
using Platform.LaboratoryPersistence.Application;
using Platform.LabMetadata;
using Platform.Api.Modules.Laboratories.Domain;

namespace Platform.Api.Modules.Laboratories.Application;

public sealed class CatalogService(
    ILaboratoryRepository laboratoryRepository,
    ILaboratoryMetadataStore? metadataStore = null)
{
    public async Task<int> GetLaboratoryCountAsync(
        CancellationToken cancellationToken = default)
    {
        var laboratories = await laboratoryRepository.ListAsync(
            cancellationToken);

        return laboratories.Count;
    }

    public Task<CatalogReadResult<IReadOnlyList<CatalogLaboratoryResponse>>> GetCatalogAsync(
        CatalogLaboratoryFilter? filter,
        CancellationToken cancellationToken = default)
        => CatalogReadOperation.RunAsync<IReadOnlyList<CatalogLaboratoryResponse>>(async () =>
        {
            if (filter is null)
                return CatalogReadResult<IReadOnlyList<CatalogLaboratoryResponse>>
                    .Failure(CatalogReadStatus.InvalidInput);

            if (metadataStore is null)
                return CatalogReadResult<IReadOnlyList<CatalogLaboratoryResponse>>
                    .Failure(CatalogReadStatus.StorageUnavailable);

            var laboratories = await laboratoryRepository.ListAsync(cancellationToken);
            var results = new List<CatalogLaboratoryResponse>();

            foreach (var laboratory in laboratories)
            {
                var result = await ReadLaboratoryAsync(laboratory, cancellationToken);
                if (result.Status == CatalogReadStatus.NotFound)
                    continue;

                if (!result.IsSuccess)
                    return CatalogReadResult<IReadOnlyList<CatalogLaboratoryResponse>>
                        .Failure(result.Status);

                results.Add(result.Value);
            }

            return CatalogReadResult<IReadOnlyList<CatalogLaboratoryResponse>>
                .Success(CatalogFilterService.Apply(results, filter));
        }, cancellationToken);

    public Task<CatalogReadResult<CatalogLaboratoryResponse>> GetLaboratoryAsync(
        Guid id,
        CancellationToken cancellationToken = default)
        => CatalogReadOperation.RunAsync(async () =>
        {
            if (id == Guid.Empty)
                return CatalogReadResult<CatalogLaboratoryResponse>
                    .Failure(CatalogReadStatus.NotFound);

            if (metadataStore is null)
                return CatalogReadResult<CatalogLaboratoryResponse>
                    .Failure(CatalogReadStatus.StorageUnavailable);

            var laboratory = await laboratoryRepository.GetByIdAsync(id, cancellationToken);
            return laboratory is null
                ? CatalogReadResult<CatalogLaboratoryResponse>.Failure(CatalogReadStatus.NotFound)
                : await ReadLaboratoryAsync(laboratory, cancellationToken);
        }, cancellationToken);

    private async Task<CatalogReadResult<CatalogLaboratoryResponse>> ReadLaboratoryAsync(
        Laboratory laboratory,
        CancellationToken cancellationToken)
    {
        var result = await metadataStore!.ReadMetadataAsync(laboratory.Id, cancellationToken);

        if (result.Status != MetadataReadStatus.Found)
        {
            var status = result.Status switch
            {
                MetadataReadStatus.NotFound => CatalogReadStatus.NotFound,
                MetadataReadStatus.Cancelled => CatalogReadStatus.Cancelled,
                MetadataReadStatus.StorageUnavailable => CatalogReadStatus.StorageUnavailable,
                _ => CatalogReadStatus.InvalidStoredData
            };
            return CatalogReadResult<CatalogLaboratoryResponse>.Failure(status);
        }

        if (result.Metadata is not { } metadata || metadata.LaboratoryId != laboratory.Id)
            return CatalogReadResult<CatalogLaboratoryResponse>
                .Failure(CatalogReadStatus.InvalidStoredData);

        return CatalogReadResult<CatalogLaboratoryResponse>.Success(new(
            laboratory.Id,
            laboratory.Title,
            laboratory.Status.ToString(),
            metadata.Objective,
            metadata.Difficulty.ToString(),
            metadata.Type.ToString(),
            metadata.Tags));
    }
}
