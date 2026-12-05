
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Platform.Api.Modules.Laboratories.Application;
using Platform.Api.Modules.Laboratories.Domain;
using Platform.LaboratoryPersistence.Application;

namespace Platform.Api.Modules.Laboratories.Infrastructure;

// LAB-01 contract adapter: map to the existing domain, never invent a second domain model.
public sealed class PostgresLaboratoryRepository(
    ILaboratoryStore store,
    ILogger<PostgresLaboratoryRepository>? logger = null) : ILaboratoryRepository
{
    private readonly ILogger<PostgresLaboratoryRepository> _logger =
        logger ?? NullLogger<PostgresLaboratoryRepository>.Instance;

    public async Task<RepositoryResult> AddAsync(Laboratory laboratory, CancellationToken ct = default)
    {
        if (laboratory is null)
        {
            return RepositoryResult.InvalidInput;
        }

        try
        {
            await store.AddAsync(new StoredLaboratory(laboratory.Id, laboratory.Title,
                laboratory.Status.ToString(), laboratory.CreatedBy, laboratory.CreatedAt, Course(laboratory)), ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return RepositoryResult.DuplicateId;
        }

        return RepositoryResult.Ok;
    }

    public async Task<Laboratory?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        (await store.GetByIdAsync(id, ct)) is { } row ? ToDomain(row) : null;

    public async Task<IReadOnlyList<Laboratory>> ListAsync(CancellationToken ct = default) =>
        (await store.ListAsync(ct)).Select(ToDomain).OfType<Laboratory>().ToList();

    public async Task<RepositoryResult> UpdateAsync(Laboratory laboratory, CancellationToken ct = default)
    {
        if (laboratory is null)
        {
            return RepositoryResult.InvalidInput;
        }

        return await store.UpdateAsync(new StoredLaboratory(laboratory.Id, laboratory.Title,
            laboratory.Status.ToString(), laboratory.CreatedBy, laboratory.CreatedAt, Course(laboratory)), ct)
            ? RepositoryResult.Ok
            : RepositoryResult.NotFound;
    }

public async Task<RepositoryResult<LabRevision>> AddRevisionAsync(
    Guid laboratoryId,
    CancellationToken ct = default)
{
    RevisionWriteResult result =
        await store.AddRevisionAsync(laboratoryId, ct);

    if (result.Status == RevisionWriteStatus.NotFound)
    {
        return RepositoryResult<LabRevision>.NotFound;
    }

    if (result.Status is RevisionWriteStatus.Conflict
        or RevisionWriteStatus.NumberLimitReached
        or RevisionWriteStatus.Cancelled)
    {
        return RepositoryResult<LabRevision>.Unavailable;
    }

    if (result.Revision is null)
    {
        return RepositoryResult<LabRevision>.Unavailable;
    }

    StoredRevision revision = result.Revision;

    LabRevisionResult created = LabRevision.Create(
        revision.Id,
        revision.LaboratoryId,
        revision.Number);

    return created.IsSuccess
        ? RepositoryResult<LabRevision>.Success(created.Revision)
        : RepositoryResult<LabRevision>.InvalidInput;
}

    public async Task<RepositoryResult<IReadOnlyList<LabRevision>>> GetRevisionsAsync(Guid laboratoryId, CancellationToken ct = default)
    {
        var rows = await store.GetRevisionsAsync(laboratoryId, ct);
        if (rows is null)
        {
            return RepositoryResult<IReadOnlyList<LabRevision>>.NotFound;
        }

        var revisions = new List<LabRevision>();
        foreach (var row in rows)
        {
            LabRevisionResult created = LabRevision.Create(row.Id, row.LaboratoryId, row.Number);
            if (!created.IsSuccess)
            {
                return RepositoryResult<IReadOnlyList<LabRevision>>.InvalidInput;
            }

            revisions.Add(created.Revision);
        }

        return RepositoryResult<IReadOnlyList<LabRevision>>.Success(revisions);
    }

    private Laboratory? ToDomain(StoredLaboratory row)
    {
        if (!Enum.TryParse<LabStatus>(row.Status, out var status) || !Enum.IsDefined(status))
        {
            LogInvalidRow(row.Id, LaboratoryError.InvalidStatus);
            return null;
        }

        LaboratoryResult restored = row.CourseId is Guid course && course != Guid.Empty
            ? Laboratory.Rehydrate(row.Id, course, row.Title, status, row.CreatedBy, row.CreatedAt)
            : Laboratory.Rehydrate(row.Id, row.Title, status, row.CreatedBy, row.CreatedAt);

        if (!restored.IsSuccess)
            LogInvalidRow(row.Id, restored.Error);

        return restored.Laboratory;
    }

    // Never log row content, the raw persisted status or storage credentials.
    private void LogInvalidRow(Guid id, LaboratoryError? error) =>
        _logger.LogError("Stored laboratory rejected: laboratoryId={LaboratoryId} reason={Reason}", id, error);

    private static Guid? Course(Laboratory laboratory) =>
        laboratory.CourseId == Guid.Empty ? null : laboratory.CourseId;
}
