using Platform.Prerequisites.Domain;

namespace Platform.Prerequisites.Contracts;

public interface IPrerequisiteRepository
{
    Task<PrerequisiteRepositoryResult<AddPrerequisiteResult>> AddAsync(
        LabPrerequisite prerequisite,
        CancellationToken cancellationToken = default);

    Task<PrerequisiteRepositoryResult<bool>> RemoveAsync(
        LabPrerequisite prerequisite,
        CancellationToken cancellationToken = default);

    Task<PrerequisiteRepositoryResult<IReadOnlyList<LabPrerequisite>>> GetForLaboratoryAsync(
        Guid laboratoryId,
        CancellationToken cancellationToken = default);
}