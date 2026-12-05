namespace Platform.LabMetadata;

public interface ILaboratoryMetadataRepository
{
    // Atomically creates metadata only when the laboratory has no metadata yet.
    // False means an existing record was preserved. Persistent adapters must
    // enforce this with a unique key/transaction, not a separate read and save.
    Task<MetadataWriteResult> TryAddAsync(
         LaboratoryMetadata metadata,
        CancellationToken cancellationToken = default);

    Task<LaboratoryMetadata?> GetByLaboratoryIdAsync(
        Guid laboratoryId,
        CancellationToken cancellationToken = default);

    async Task<MetadataReadResult> ReadMetadataAsync(
        Guid laboratoryId,
        CancellationToken cancellationToken = default)
    {
        var metadata = await GetByLaboratoryIdAsync(
            laboratoryId,
            cancellationToken);

        return metadata is null
            ? new MetadataReadResult(MetadataReadStatus.NotFound)
            : new MetadataReadResult(
                MetadataReadStatus.Found,
                metadata);
    }

    Task<MetadataWriteResult> SaveAsync(
        LaboratoryMetadata metadata,
        CancellationToken cancellationToken = default);
}