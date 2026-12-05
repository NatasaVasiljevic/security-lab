
using System.Collections.Concurrent;

namespace Platform.LabMetadata;

public sealed class InMemoryLaboratoryMetadataRepository
    : ILaboratoryMetadataRepository
{
    private readonly ConcurrentDictionary<Guid, LaboratoryMetadata>
        metadata = new();

    public Task<MetadataWriteResult> TryAddAsync(
    LaboratoryMetadata laboratoryMetadata,
    CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
            return Task.FromResult(
                new MetadataWriteResult(MetadataWriteStatus.Cancelled));

        if (laboratoryMetadata is null)
            return Task.FromResult(
                new MetadataWriteResult(MetadataWriteStatus.InvalidMetadata));

        var added = metadata.TryAdd(
            laboratoryMetadata.LaboratoryId,
            laboratoryMetadata);

        return Task.FromResult(
            new MetadataWriteResult(
                added
                    ? MetadataWriteStatus.Success
                    : MetadataWriteStatus.AlreadyExists));
    }

    public async Task<LaboratoryMetadata?> GetByLaboratoryIdAsync(
     Guid laboratoryId,
     CancellationToken cancellationToken = default)
    {
        var result = await ReadMetadataAsync(
            laboratoryId,
            cancellationToken);

        return result.Metadata;
    }

    public Task<MetadataReadResult> ReadMetadataAsync(
        Guid laboratoryId,
        CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromResult(
                new MetadataReadResult(
                    MetadataReadStatus.Cancelled));
        }

        if (!metadata.TryGetValue(laboratoryId, out var result))
        {
            return Task.FromResult(
                new MetadataReadResult(
                    MetadataReadStatus.NotFound));
        }

        return Task.FromResult(
            new MetadataReadResult(
                MetadataReadStatus.Found,
                result));
    }

    public Task<MetadataWriteResult> SaveAsync(
    LaboratoryMetadata laboratoryMetadata,
    CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
            return Task.FromResult(
                new MetadataWriteResult(MetadataWriteStatus.Cancelled));

        if (laboratoryMetadata is null)
            return Task.FromResult(
                new MetadataWriteResult(MetadataWriteStatus.InvalidMetadata));

        metadata[laboratoryMetadata.LaboratoryId] = laboratoryMetadata;

        return Task.FromResult(
            new MetadataWriteResult(MetadataWriteStatus.Success));
    }
}
