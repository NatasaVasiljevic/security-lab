using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Platform.Prerequisites.Contracts;
using Platform.Prerequisites.Domain;

namespace Platform.Prerequisites.Application;

public sealed class PrerequisiteAccessService : IPrerequisiteAccessService
{
    private readonly IPrerequisiteRepository _prerequisiteRepository;
    private readonly ICompletedLaboratories _completedLaboratories;

    public PrerequisiteAccessService(
        IPrerequisiteRepository prerequisiteRepository,
        ICompletedLaboratories completedLaboratories)
    {
        _prerequisiteRepository = prerequisiteRepository;
        _completedLaboratories = completedLaboratories;
    }

    public async Task<PrerequisiteAccessResult> CheckAccessAsync(
        Guid studentId,
        Guid laboratoryId,
        CancellationToken cancellationToken = default)
    {
        if (studentId == Guid.Empty)
        {
            return PrerequisiteAccessResult.Failure(
                PrerequisiteAccessError.InvalidStudentId);
        }

        if (laboratoryId == Guid.Empty)
        {
            return PrerequisiteAccessResult.Failure(
                PrerequisiteAccessError.InvalidLaboratoryId);
        }

        var prerequisitesResult =
            await _prerequisiteRepository.GetForLaboratoryAsync(
                laboratoryId,
                cancellationToken);

        if (!prerequisitesResult.IsSuccess)
        {
            var error = prerequisitesResult.Error switch
            {
                PrerequisiteRepositoryError.InvalidPrerequisite =>
                    PrerequisiteAccessError.InvalidPrerequisite,

                _ => PrerequisiteAccessError.StorageUnavailable
            };

            return PrerequisiteAccessResult.Failure(error);
        }

        IReadOnlyList<LabPrerequisite> prerequisites =
            prerequisitesResult.Value!;

        IReadOnlySet<Guid> completedLaboratories;

        try
        {
            completedLaboratories =
                await _completedLaboratories.GetCompletedAsync(
                    studentId,
                    cancellationToken);
        }
        catch (DbException)
        {
            return PrerequisiteAccessResult.Failure(
                PrerequisiteAccessError.StorageUnavailable);
        }
        catch (DbUpdateException)
        {
            return PrerequisiteAccessResult.Failure(
                PrerequisiteAccessError.StorageUnavailable);
        }
        catch (TimeoutException)
        {
            return PrerequisiteAccessResult.Failure(
                PrerequisiteAccessError.StorageUnavailable);
        }

        List<Guid> missingPrerequisites = prerequisites
            .Where(prerequisite =>
                !completedLaboratories.Contains(
                    prerequisite.RequiredLaboratoryId))
            .Select(prerequisite =>
                prerequisite.RequiredLaboratoryId)
            .ToList();

        return new PrerequisiteAccessResult(
            missingPrerequisites.Count == 0,
            missingPrerequisites);
    }
}