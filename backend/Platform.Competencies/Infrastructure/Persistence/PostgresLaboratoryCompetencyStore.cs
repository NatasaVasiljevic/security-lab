using Microsoft.EntityFrameworkCore;
using Platform.Competencies.Contracts;
using Platform.Competencies.Domain;

namespace Platform.Competencies.Infrastructure.Persistence;

public sealed class PostgresLaboratoryCompetencyStore(CompetenciesDbContext context)
    : ILaboratoryCompetencyStore, ICompetencyCatalog
{
    public async Task<IReadOnlyList<Competency>> ListAsync(CancellationToken cancellationToken = default) =>
        await context.Competencies.AsNoTracking().OrderBy(x => x.Name).ThenBy(x => x.Id).ToListAsync(cancellationToken);

    public async Task<CompetencyResult<bool>> AddAsync(Guid laboratoryId, Guid competencyId, CancellationToken cancellationToken = default)
    {
        CompetencyResultStatus validation = LaboratoryCompetency.ValidateIds(laboratoryId, competencyId);
        if (validation != CompetencyResultStatus.Ok)
            return new(validation);
        if (!await context.Competencies.AnyAsync(x => x.Id == competencyId, cancellationToken))
            return new(CompetencyResultStatus.CompetencyNotFound);

        // The composite key and ON CONFLICT make retries and concurrent additions idempotent.
        int inserted = await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO prg04.laboratory_competencies ("LaboratoryId", "CompetencyId")
            VALUES ({laboratoryId}, {competencyId})
            ON CONFLICT ("LaboratoryId", "CompetencyId") DO NOTHING
            """, cancellationToken);
        return new(CompetencyResultStatus.Ok, inserted == 1);
    }

    public async Task<CompetencyResult<bool>> RemoveAsync(Guid laboratoryId, Guid competencyId, CancellationToken cancellationToken = default)
    {
        CompetencyResultStatus validation = LaboratoryCompetency.ValidateIds(laboratoryId, competencyId);
        if (validation != CompetencyResultStatus.Ok)
            return new(validation);

        int deleted = await context.LaboratoryCompetencies
            .Where(x => x.LaboratoryId == laboratoryId && x.CompetencyId == competencyId)
            .ExecuteDeleteAsync(cancellationToken);
        return new(CompetencyResultStatus.Ok, deleted == 1);
    }

    public async Task<CompetencyResult<IReadOnlyList<Competency>>> GetForLaboratoryAsync(
        Guid laboratoryId, CancellationToken cancellationToken = default)
    {
        if (laboratoryId == Guid.Empty)
            return new(CompetencyResultStatus.InvalidLaboratoryId);

        var competencies = await (from link in context.LaboratoryCompetencies.AsNoTracking()
                      join competency in context.Competencies.AsNoTracking() on link.CompetencyId equals competency.Id
                      where link.LaboratoryId == laboratoryId
                      orderby competency.Name, competency.Id
                      select competency).ToListAsync(cancellationToken);
        return new(CompetencyResultStatus.Ok, competencies);
    }
}
