using Microsoft.EntityFrameworkCore;
using Platform.LabMetadata;
using Platform.LaboratoryPersistence.Application;
using Platform.LaboratoryPersistence.Infrastructure.Persistence;

namespace Platform.Api.Modules.Laboratories.Infrastructure;

// LAB-02 adapter over the existing catalog storage; owns no schema or migrations.
public sealed class PersistentMetadataRepository(
    LaboratoryDbContext context,
    ILaboratoryMetadataStore store) : ILaboratoryMetadataRepository
{
    public Task<LaboratoryMetadata?> GetByLaboratoryIdAsync(Guid id, CancellationToken cancellationToken = default) =>
        store.GetAsync(id, cancellationToken);

    public Task<MetadataReadResult> ReadMetadataAsync(
        Guid id,
        CancellationToken cancellationToken = default) =>
        store.ReadMetadataAsync(id, cancellationToken);

    public Task<MetadataWriteResult> SaveAsync(
        LaboratoryMetadata metadata,
        CancellationToken cancellationToken = default) =>
        store.SaveAsync(metadata, cancellationToken);

    public async Task<MetadataWriteResult> TryAddAsync(
    LaboratoryMetadata metadata,
    CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
            return new(MetadataWriteStatus.Cancelled);

        if (metadata is null)
            return new(MetadataWriteStatus.InvalidMetadata);

        var difficulty = metadata.Difficulty.ToString();
        var type = metadata.Type.ToString();
        var tags = metadata.Tags.ToList();

        try
        {
            var affected = await context.Laboratories
                .Where(row => row.Id == metadata.LaboratoryId &&
                    (row.Goal == null &&
                     row.Difficulty == null &&
                     row.Type == null))
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(row => row.Goal, metadata.Objective)
                    .SetProperty(row => row.Difficulty, difficulty)
                    .SetProperty(row => row.Type, type)
                    .SetProperty(row => row.Tags, tags),
                    cancellationToken);

            if (affected == 1)
                return new(MetadataWriteStatus.Success);

            var exists = await context.Laboratories
                .AnyAsync(row => row.Id == metadata.LaboratoryId,
                    cancellationToken);

            return new(exists
                ? MetadataWriteStatus.AlreadyExists
                : MetadataWriteStatus.LaboratoryNotFound);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            return new(MetadataWriteStatus.Cancelled);
        }
        catch (Npgsql.NpgsqlException)
        {
            return new(MetadataWriteStatus.StorageUnavailable);
        }
    }
}
