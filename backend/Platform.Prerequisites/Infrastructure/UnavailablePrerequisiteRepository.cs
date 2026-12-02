using Platform.Prerequisites.Contracts;
using Platform.Prerequisites.Domain;

namespace Platform.Prerequisites.Infrastructure;

public sealed class UnavailablePrerequisiteRepository : IPrerequisiteRepository
{
    public Task<PrerequisiteRepositoryResult<AddPrerequisiteResult>> AddAsync(
        LabPrerequisite prerequisite,
        CancellationToken cancellationToken = default)
        => Task.FromResult(
            PrerequisiteRepositoryResult<AddPrerequisiteResult>.Failure(
                PrerequisiteRepositoryError.StorageUnavailable));

    public Task<PrerequisiteRepositoryResult<bool>> RemoveAsync(
        LabPrerequisite prerequisite,
        CancellationToken cancellationToken = default)
        => Task.FromResult(
            PrerequisiteRepositoryResult<bool>.Failure(
                PrerequisiteRepositoryError.StorageUnavailable));

    public Task<PrerequisiteRepositoryResult<IReadOnlyList<LabPrerequisite>>> GetForLaboratoryAsync(
        Guid laboratoryId,
        CancellationToken cancellationToken = default)
        => Task.FromResult(
            PrerequisiteRepositoryResult<IReadOnlyList<LabPrerequisite>>.Failure(
                PrerequisiteRepositoryError.StorageUnavailable));
}