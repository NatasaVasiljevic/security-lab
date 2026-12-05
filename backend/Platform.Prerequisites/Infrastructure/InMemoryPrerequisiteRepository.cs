using Platform.Prerequisites.Contracts;
using Platform.Prerequisites.Domain;

namespace Platform.Prerequisites.Infrastructure;

public sealed class InMemoryPrerequisiteRepository : IPrerequisiteRepository
{
    private readonly List<LabPrerequisite> _prerequisites = new();
    private readonly object _lock = new();

    public Task<PrerequisiteRepositoryResult<AddPrerequisiteResult>> AddAsync(
        LabPrerequisite prerequisite,
        CancellationToken cancellationToken = default)
    {
        if (prerequisite is null)
            return Task.FromResult(PrerequisiteRepositoryResult<AddPrerequisiteResult>
                .Failure(PrerequisiteRepositoryError.InvalidPrerequisite));

        lock (_lock)
        {
            if (PrerequisiteRules.IsDuplicate(_prerequisites, prerequisite))
            {
                return Task.FromResult(
                    PrerequisiteRepositoryResult<AddPrerequisiteResult>.Success(
                        AddPrerequisiteResult.Duplicate));
            }

            if (PrerequisiteRules.WouldCreateCycle(_prerequisites, prerequisite))
            {
                return Task.FromResult(
                    PrerequisiteRepositoryResult<AddPrerequisiteResult>.Success(
                        AddPrerequisiteResult.WouldCreateCycle));
            }

            _prerequisites.Add(prerequisite);

            return Task.FromResult(
                PrerequisiteRepositoryResult<AddPrerequisiteResult>.Success(
                    AddPrerequisiteResult.Added));
        }
    }

    public Task<PrerequisiteRepositoryResult<bool>> RemoveAsync(
        LabPrerequisite prerequisite,
        CancellationToken cancellationToken = default)
    {
        if (prerequisite is null)
            return Task.FromResult(PrerequisiteRepositoryResult<bool>
                .Failure(PrerequisiteRepositoryError.InvalidPrerequisite));

        lock (_lock)
        {
            int removed = _prerequisites.RemoveAll(item =>
                item.LaboratoryId == prerequisite.LaboratoryId &&
                item.RequiredLaboratoryId == prerequisite.RequiredLaboratoryId);

            return Task.FromResult(
                PrerequisiteRepositoryResult<bool>.Success(removed > 0));
        }
    }

    public Task<PrerequisiteRepositoryResult<IReadOnlyList<LabPrerequisite>>> GetForLaboratoryAsync(
        Guid laboratoryId,
        CancellationToken cancellationToken = default)
    {
        if (laboratoryId == Guid.Empty)
            return Task.FromResult(PrerequisiteRepositoryResult<IReadOnlyList<LabPrerequisite>>
                .Failure(PrerequisiteRepositoryError.InvalidPrerequisite));

        lock (_lock)
        {
            IReadOnlyList<LabPrerequisite> result = _prerequisites
                .Where(item => item.LaboratoryId == laboratoryId)
                .ToList();

            return Task.FromResult(
                PrerequisiteRepositoryResult<IReadOnlyList<LabPrerequisite>>.Success(result));
        }
    }
}
