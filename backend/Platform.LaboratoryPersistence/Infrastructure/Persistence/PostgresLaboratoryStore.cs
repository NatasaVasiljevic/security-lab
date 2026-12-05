
using System.Data;
using Microsoft.EntityFrameworkCore;
using Platform.LaboratoryPersistence.Application;
using Platform.LaboratoryPersistence.Infrastructure.Persistence.Entities;
using Platform.LabMetadata;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Npgsql;

namespace Platform.LaboratoryPersistence.Infrastructure.Persistence;

public sealed class PostgresLaboratoryStore(
    LaboratoryDbContext context,
    ILogger<PostgresLaboratoryStore>? logger = null)
    : ILaboratoryStore, ILaboratoryMetadataStore, ILabPrerequisiteStore
{
    private readonly ILogger<PostgresLaboratoryStore> _logger =
        logger ?? NullLogger<PostgresLaboratoryStore>.Instance;
    public async Task AddAsync(StoredLaboratory lab, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(lab);
        context.Laboratories.Add(new LaboratoryRecord
        {
            Id = lab.Id, Title = lab.Title, Status = lab.Status,
            CreatedBy = lab.CreatedBy, CreatedAt = lab.CreatedAt, CourseId = lab.CourseId
        });
        await context.SaveChangesAsync(ct);
    }

    public async Task<StoredLaboratory?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        (await context.Laboratories.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct)) is { } r
            ? ToStored(r) : null;

    public async Task<IReadOnlyList<StoredLaboratory>> ListAsync(CancellationToken ct = default) =>
        (await context.Laboratories.AsNoTracking().OrderBy(x => x.CreatedAt).ToListAsync(ct))
        .Select(ToStored).ToList();

    public async Task<bool> UpdateAsync(StoredLaboratory lab, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(lab);
        var r = await context.Laboratories.FirstOrDefaultAsync(x => x.Id == lab.Id, ct);
        if (r is null) return false;
        // Course association is immutable through normal edits, including legacy null courses.
        r.Title = lab.Title;
        r.Status = lab.Status;
        await context.SaveChangesAsync(ct);
        return true;
    }

public async Task<RevisionWriteResult> AddRevisionAsync(
    Guid laboratoryId,
    CancellationToken ct = default)
{
    const int maxAttempts = 20;

    if (ct.IsCancellationRequested)
    {
        return RevisionWriteResult.Cancelled;
    }

    for (int attempt = 1; attempt <= maxAttempts; attempt++)
    {
        // Do not start a new transaction after cancellation.
        if (ct.IsCancellationRequested)
        {
            return RevisionWriteResult.Cancelled;
        }

        LabRevisionRecord? record = null;

        try
        {
            await using var transaction =
                await context.Database.BeginTransactionAsync(
                    IsolationLevel.Serializable, ct);

            bool exists = await context.Laboratories
                .AsNoTracking()
                .AnyAsync(x => x.Id == laboratoryId, ct);

            if (!exists)
                return RevisionWriteResult.NotFound;

            int lastNumber = await context.LabRevisions
                .AsNoTracking()
                .Where(x => x.LaboratoryId == laboratoryId)
                .MaxAsync(x => (int?)x.Number, ct) ?? 0;

            // Prevent integer overflow when the maximum revision number is reached.
            if (lastNumber == int.MaxValue)
            {
                return RevisionWriteResult.NumberLimitReached;
            }

            record = new LabRevisionRecord
            {
                Id = Guid.NewGuid(),
                LaboratoryId = laboratoryId,
                Number = lastNumber + 1
            };

            context.LabRevisions.Add(record);

            await context.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);

            return RevisionWriteResult.Success(
                new StoredRevision(
                    record.Id,
                    record.LaboratoryId,
                    record.Number));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Cancellation is a controlled outcome, not a retry conflict.
            return RevisionWriteResult.Cancelled;
        }
        catch (Exception ex) when (IsRevisionConflict(ex))
        {
            // Transaction is disposed and rolled back.
            // The next attempt reads the latest revision again.
            if (attempt == maxAttempts)
                return RevisionWriteResult.Conflict;
        }
        finally
        {
            // SaveChanges failure leaves the entity tracked.
            // Never reuse it during the next transaction.
            if (record is not null)
            {
                EntityEntry<LabRevisionRecord> entry =
                    context.Entry(record);

                entry.State = EntityState.Detached;
            }
        }

        // Backoff reduces collisions between concurrent requests.
        int delayMs = Math.Min(10 * attempt * attempt, 250);

        try
        {
            await Task.Delay(delayMs, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Cancellation during retry backoff is also controlled.
            return RevisionWriteResult.Cancelled;
        }
    }

    return RevisionWriteResult.Conflict;
}


private static bool IsRevisionConflict(Exception exception)
{
    // EF Core can wrap PostgreSQL exceptions in several layers.
    // Inspect the entire exception chain.
    for (Exception? current = exception;
         current is not null;
         current = current.InnerException)
    {
        if (current is not PostgresException postgresException)
            continue;

        if (postgresException.SqlState ==
            PostgresErrorCodes.SerializationFailure)
        {
            return true;
        }

        if (postgresException.SqlState ==
                PostgresErrorCodes.UniqueViolation &&
            postgresException.ConstraintName ==
                "IX_lab_revisions_LaboratoryId_Number")
        {
            return true;
        }
    }

    return false;
}

    public async Task<IReadOnlyList<StoredRevision>?> GetRevisionsAsync(Guid laboratoryId, CancellationToken ct = default)
    {
        if (!await context.Laboratories.AnyAsync(x => x.Id == laboratoryId, ct)) return null;
        return await context.LabRevisions.AsNoTracking().Where(x => x.LaboratoryId == laboratoryId)
            .OrderBy(x => x.Number).Select(x => new StoredRevision(x.Id, x.LaboratoryId, x.Number))
            .ToListAsync(ct);
    }

    public async Task<LaboratoryMetadata?> GetAsync(
    Guid laboratoryId,
    CancellationToken ct = default)
    {
        var result = await ReadMetadataAsync(laboratoryId, ct);
        return result.Metadata;
    }

    public async Task<MetadataReadResult> ReadMetadataAsync(
        Guid laboratoryId,
        CancellationToken ct = default)
    {
        var r = await context.Laboratories
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == laboratoryId, ct);

        if (r is null)
            return new(MetadataReadStatus.NotFound);

        if (r.Goal is null &&
            r.Difficulty is null &&
            r.Type is null)
            return new(MetadataReadStatus.NotFound);

        if (r.Goal is null ||
            r.Difficulty is null ||
            r.Type is null)
        {
            _logger.LogError(
                "Incomplete metadata for laboratory {LaboratoryId}.",
                laboratoryId);

            return new(MetadataReadStatus.InvalidStoredData);
        }

        if (!Enum.TryParse<LaboratoryDifficulty>(
                r.Difficulty, out var difficulty) ||
            !Enum.IsDefined(difficulty))
        {
            _logger.LogError(
                "Invalid stored difficulty for laboratory {LaboratoryId}.",
                laboratoryId);

            return new(MetadataReadStatus.InvalidStoredData);
        }

        if (!Enum.TryParse<LaboratoryType>(
                r.Type, out var type) ||
            !Enum.IsDefined(type))
        {
            _logger.LogError(
                "Invalid stored type for laboratory {LaboratoryId}.",
                laboratoryId);

            return new(MetadataReadStatus.InvalidStoredData);
        }

        var result = LaboratoryMetadata.Restore(
            r.Id,
            r.Goal,
            difficulty,
            type,
            r.Tags);

        if (!result.IsSuccess)
        {
            _logger.LogError(
                "Stored metadata validation failed for laboratory {LaboratoryId}.",
                laboratoryId);

            return new(MetadataReadStatus.InvalidStoredData);
        }

        return new(MetadataReadStatus.Found, result.Value);
    }

    public async Task<MetadataWriteResult> SaveAsync(
    LaboratoryMetadata metadata,
    CancellationToken ct = default)
    {
        if (ct.IsCancellationRequested)
            return new(MetadataWriteStatus.Cancelled);

        if (metadata is null)
            return new(MetadataWriteStatus.InvalidMetadata);

        try
        {
            var affected = await context.Laboratories
                .Where(x => x.Id == metadata.LaboratoryId)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(x => x.Goal, metadata.Objective)
                    .SetProperty(x => x.Difficulty, metadata.Difficulty.ToString())
                    .SetProperty(x => x.Type, metadata.Type.ToString())
                    .SetProperty(x => x.Tags, metadata.Tags.ToList()),
                    ct);

            return new(affected == 0
                ? MetadataWriteStatus.LaboratoryNotFound
                : MetadataWriteStatus.Success);
        }
        catch (OperationCanceledException)
            when (ct.IsCancellationRequested)
        {
            return new(MetadataWriteStatus.Cancelled);
        }
        catch (NpgsqlException)
        {
            return new(MetadataWriteStatus.StorageUnavailable);
        }
    }

    public async Task<PrerequisiteStoreResult<bool>> AddAsync(Guid laboratoryId, Guid prerequisiteLabId, CancellationToken ct = default)
    {
        if (laboratoryId == Guid.Empty || prerequisiteLabId == Guid.Empty || laboratoryId == prerequisiteLabId)
            return PrerequisiteStoreResult<bool>.InvalidInput;
        context.LabPrerequisites.Add(new LabPrerequisiteRecord
            { LaboratoryId = laboratoryId, PrerequisiteLabId = prerequisiteLabId });
        await context.SaveChangesAsync(ct);
        return PrerequisiteStoreResult<bool>.Success(true);
    }

    public async Task RemoveAsync(Guid laboratoryId, Guid prerequisiteLabId, CancellationToken ct = default)
    {
        await context.LabPrerequisites
            .Where(x => x.LaboratoryId == laboratoryId && x.PrerequisiteLabId == prerequisiteLabId)
            .ExecuteDeleteAsync(ct);
    }

    public async Task<IReadOnlyList<Guid>> GetIdsAsync(Guid laboratoryId, CancellationToken ct = default) =>
        await context.LabPrerequisites.AsNoTracking().Where(x => x.LaboratoryId == laboratoryId)
            .Select(x => x.PrerequisiteLabId).ToListAsync(ct);


    public const long PrerequisiteLockKey = 2006;

    public async Task<PrerequisiteStoreResult<T>> RunInPrerequisiteLockAsync<T>(
        Func<CancellationToken, Task<T>> action,
        CancellationToken ct = default)
    {
        if (action is null)
            return PrerequisiteStoreResult<T>.InvalidInput;

        if (context.Database.CurrentTransaction is not null)
        {
            await context.Database.ExecuteSqlAsync(
                $"SELECT pg_advisory_xact_lock({PrerequisiteLockKey})",ct);
            return PrerequisiteStoreResult<T>.Success(await action(ct));
        }

        await using var transaction =
            await context.Database.BeginTransactionAsync(ct);

        await context.Database.ExecuteSqlAsync(
            $"SELECT pg_advisory_xact_lock({PrerequisiteLockKey})",
            ct);

        T result = await action(ct);
        await transaction.CommitAsync(ct);
        return PrerequisiteStoreResult<T>.Success(result);
    }
    private static StoredLaboratory ToStored(LaboratoryRecord r) =>
        new(r.Id, r.Title, r.Status, r.CreatedBy, r.CreatedAt, r.CourseId);
}
