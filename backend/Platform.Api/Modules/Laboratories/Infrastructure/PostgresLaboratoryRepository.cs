using Microsoft.EntityFrameworkCore;
using Npgsql;
using Platform.Api.Modules.Laboratories.Application;
using Platform.Api.Modules.Laboratories.Domain;
using Platform.LaboratoryPersistence.Application;

namespace Platform.Api.Modules.Laboratories.Infrastructure;

// LAB-01 contract adapter: map to the existing domain, never invent a second domain model.
public sealed class PostgresLaboratoryRepository(ILaboratoryStore store) : ILaboratoryRepository
{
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
        (await store.ListAsync(ct)).Select(ToDomain).ToList();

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

    public async Task<RepositoryResult<LabRevision>> AddRevisionAsync(Guid laboratoryId, CancellationToken ct = default)
    {
        var revision = await store.AddRevisionAsync(laboratoryId, ct);
        if (revision is null)
        {
            return RepositoryResult<LabRevision>.NotFound;
        }

        LabRevisionResult created = LabRevision.Create(revision.Id, revision.LaboratoryId, revision.Number);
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

    private static Laboratory ToDomain(StoredLaboratory row) =>
        row.CourseId is Guid course && course != Guid.Empty
            ? Laboratory.Rehydrate(row.Id, course, row.Title, Enum.Parse<LabStatus>(row.Status), row.CreatedBy, row.CreatedAt)
            : Laboratory.Rehydrate(row.Id, row.Title, Enum.Parse<LabStatus>(row.Status), row.CreatedBy, row.CreatedAt);

    private static Guid? Course(Laboratory laboratory) =>
        laboratory.CourseId == Guid.Empty ? null : laboratory.CourseId;
}
