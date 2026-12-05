using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Platform.LaboratoryPersistence.Application;
using Platform.Prerequisites.Contracts;
using Platform.Prerequisites.Domain;

namespace Platform.Prerequisites.Infrastructure;

public sealed class LabPrerequisiteStoreAdapter : IPrerequisiteRepository
{
    private readonly ILabPrerequisiteStore? _store;

    public LabPrerequisiteStoreAdapter(ILabPrerequisiteStore? store)
    {
        _store = store;
    }

    public async Task<PrerequisiteRepositoryResult<AddPrerequisiteResult>> AddAsync(
        LabPrerequisite prerequisite,
        CancellationToken cancellationToken = default)
    {
        if (_store is not { } store)
        {
            return PrerequisiteRepositoryResult<AddPrerequisiteResult>
                .Failure(PrerequisiteRepositoryError.StorageUnavailable);
        }

        if (prerequisite is null)
        {
            return PrerequisiteRepositoryResult<AddPrerequisiteResult>
                .Failure(PrerequisiteRepositoryError.InvalidPrerequisite);
        }

        return await ExecuteStorageOperationAsync(async () =>
        {
            var locked = await store.RunInPrerequisiteLockAsync(
                ct => AddInsideLockAsync(store, prerequisite, ct),
                cancellationToken);
            return locked.IsSuccess
                ? locked.Value!
                : PrerequisiteRepositoryResult<AddPrerequisiteResult>
                    .Failure(PrerequisiteRepositoryError.InvalidPrerequisite);
        });
    }

    private static async Task<PrerequisiteRepositoryResult<AddPrerequisiteResult>>
        AddInsideLockAsync(
            ILabPrerequisiteStore store,
            LabPrerequisite prerequisite,
            CancellationToken cancellationToken)
    {
        IReadOnlyList<Guid> existingIds =
            await store.GetIdsAsync(
                prerequisite.LaboratoryId,
                cancellationToken);

        if (existingIds.Contains(prerequisite.RequiredLaboratoryId))
        {
            return PrerequisiteRepositoryResult<AddPrerequisiteResult>
                .Success(AddPrerequisiteResult.Duplicate);
        }

        var chainResult = await LoadChainAsync(
            store,
            prerequisite.RequiredLaboratoryId,
            cancellationToken);

        if (!chainResult.IsSuccess)
        {
            return PrerequisiteRepositoryResult<AddPrerequisiteResult>
                .Failure(chainResult.Error!.Value);
        }

        if (PrerequisiteRules.WouldCreateCycle(
            chainResult.Value!, prerequisite))
        {
            return PrerequisiteRepositoryResult<AddPrerequisiteResult>
                .Success(AddPrerequisiteResult.WouldCreateCycle);
        }

        var added = await store.AddAsync(
            prerequisite.LaboratoryId,
            prerequisite.RequiredLaboratoryId,
            cancellationToken);

        if (!added.IsSuccess || !added.Value)
            return PrerequisiteRepositoryResult<AddPrerequisiteResult>
                .Failure(PrerequisiteRepositoryError.InvalidPrerequisite);

        return PrerequisiteRepositoryResult<AddPrerequisiteResult>
            .Success(AddPrerequisiteResult.Added);
    }

    public async Task<PrerequisiteRepositoryResult<bool>> RemoveAsync(
        LabPrerequisite prerequisite,
        CancellationToken cancellationToken = default)
    {
        if (_store is not { } store)
        {
            return PrerequisiteRepositoryResult<bool>
                .Failure(PrerequisiteRepositoryError.StorageUnavailable);
        }

        if (prerequisite is null)
        {
            return PrerequisiteRepositoryResult<bool>
                .Failure(PrerequisiteRepositoryError.InvalidPrerequisite);
        }

        return await ExecuteStorageOperationAsync(async () =>
        {
            IReadOnlyList<Guid> existing =
                await store.GetIdsAsync(
                    prerequisite.LaboratoryId,
                    cancellationToken);

            if (!existing.Contains(prerequisite.RequiredLaboratoryId))
            {
                return PrerequisiteRepositoryResult<bool>.Success(false);
            }

            await store.RemoveAsync(
                prerequisite.LaboratoryId,
                prerequisite.RequiredLaboratoryId,
                cancellationToken);

            return PrerequisiteRepositoryResult<bool>.Success(true);
        });
    }

    public async Task<PrerequisiteRepositoryResult<IReadOnlyList<LabPrerequisite>>>
        GetForLaboratoryAsync(
            Guid laboratoryId,
            CancellationToken cancellationToken = default)
    {
        if (_store is not { } store)
        {
            return PrerequisiteRepositoryResult<IReadOnlyList<LabPrerequisite>>
                .Failure(PrerequisiteRepositoryError.StorageUnavailable);
        }

        if (laboratoryId == Guid.Empty)
        {
            return PrerequisiteRepositoryResult<IReadOnlyList<LabPrerequisite>>
                .Failure(PrerequisiteRepositoryError.InvalidPrerequisite);
        }

        return await ExecuteStorageOperationAsync(async () =>
        {
            IReadOnlyList<Guid> ids =
                await store.GetIdsAsync(
                    laboratoryId,
                    cancellationToken);

            var prerequisites = new List<LabPrerequisite>();

            foreach (var id in ids)
            {
                var result = LabPrerequisite.Create(laboratoryId, id);

                if (!result.IsSuccess)
                {
                    return PrerequisiteRepositoryResult<IReadOnlyList<LabPrerequisite>>
                        .Failure(PrerequisiteRepositoryError.InvalidPrerequisite);
                }

                prerequisites.Add(result.Value!);
            }

            return PrerequisiteRepositoryResult<IReadOnlyList<LabPrerequisite>>
                .Success(prerequisites);
        });
    }

    private static async Task<PrerequisiteRepositoryResult<List<LabPrerequisite>>>
        LoadChainAsync(
            ILabPrerequisiteStore store,
            Guid startLaboratoryId,
            CancellationToken cancellationToken)
    {
        var chain = new List<LabPrerequisite>();
        var visited = new HashSet<Guid>();
        var toVisit = new Stack<Guid>();

        toVisit.Push(startLaboratoryId);

        while (toVisit.Count > 0)
        {
            Guid current = toVisit.Pop();

            if (!visited.Add(current))
            {
                continue;
            }

            IReadOnlyList<Guid> requiredIds =
                await store.GetIdsAsync(
                    current,
                    cancellationToken);

            foreach (Guid requiredId in requiredIds)
            {
                var result = LabPrerequisite.Create(current, requiredId);

                if (!result.IsSuccess)
                {
                    return PrerequisiteRepositoryResult<List<LabPrerequisite>>
                        .Failure(PrerequisiteRepositoryError.InvalidPrerequisite);
                }

                chain.Add(result.Value!);
                toVisit.Push(requiredId);
            }
        }

        return PrerequisiteRepositoryResult<List<LabPrerequisite>>
            .Success(chain);
    }

    private static async Task<PrerequisiteRepositoryResult<T>>
    ExecuteStorageOperationAsync<T>(
        Func<Task<PrerequisiteRepositoryResult<T>>> operation)
    {
        try
        {
            return await operation();
        }
        catch (DbException)
        {
            return PrerequisiteRepositoryResult<T>
                .Failure(PrerequisiteRepositoryError.StorageUnavailable);
        }
        catch (DbUpdateException)
        {
            return PrerequisiteRepositoryResult<T>
                .Failure(PrerequisiteRepositoryError.StorageUnavailable);
        }
        catch (TimeoutException)
        {
            return PrerequisiteRepositoryResult<T>
                .Failure(PrerequisiteRepositoryError.StorageUnavailable);
        }
        catch (InvalidOperationException ex)
            when (ex.InnerException is DbException or DbUpdateException or TimeoutException)
        {
            return PrerequisiteRepositoryResult<T>
                .Failure(PrerequisiteRepositoryError.StorageUnavailable);
        }
    }
}
