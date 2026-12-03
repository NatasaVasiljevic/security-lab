using Platform.Competencies.Domain;

namespace Platform.Competencies.Contracts;

// Storage only. It neither resolves a laboratory nor authenticates or authorizes a caller.
// The PRG-04 application boundary checks the active identity, laboratory existence
// and operation-specific authorization before calling this storage contract.
public interface ILaboratoryCompetencyStore
{
    // An OK result carries false if the relationship already exists.
    Task<CompetencyResult<bool>> AddAsync(Guid laboratoryId, Guid competencyId, CancellationToken cancellationToken = default);
    // Removes only this relationship, not the competency or any other laboratory's links.
    Task<CompetencyResult<bool>> RemoveAsync(Guid laboratoryId, Guid competencyId, CancellationToken cancellationToken = default);
    Task<CompetencyResult<IReadOnlyList<Competency>>> GetForLaboratoryAsync(Guid laboratoryId, CancellationToken cancellationToken = default);
}
