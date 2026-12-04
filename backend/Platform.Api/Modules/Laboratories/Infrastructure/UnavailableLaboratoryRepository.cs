using Platform.Api.Modules.Laboratories.Application;
using Platform.Api.Modules.Laboratories.Domain;

namespace Platform.Api.Modules.Laboratories.Infrastructure;

// Fail closed when no persistent store is configured outside Development.
// It does not prevent the API's unrelated, access-denied routes from starting.
// Nothing is read or written: writes return Unavailable, reads find nothing (Result pattern, no exceptions).
public sealed class UnavailableLaboratoryRepository : ILaboratoryRepository
{
    private static readonly IReadOnlyList<Laboratory> NoLaboratories = Array.Empty<Laboratory>();

    public Task<RepositoryResult> AddAsync(Laboratory laboratory, CancellationToken cancellationToken = default) =>
        Task.FromResult(RepositoryResult.Unavailable);

    public Task<Laboratory?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
        Task.FromResult<Laboratory?>(null);

    public Task<IReadOnlyList<Laboratory>> ListAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(NoLaboratories);

    public Task<RepositoryResult> UpdateAsync(Laboratory laboratory, CancellationToken cancellationToken = default) =>
        Task.FromResult(RepositoryResult.Unavailable);

    public Task<RepositoryResult<LabRevision>> AddRevisionAsync(Guid laboratoryId, CancellationToken cancellationToken = default) =>
        Task.FromResult(RepositoryResult<LabRevision>.Unavailable);

    public Task<RepositoryResult<IReadOnlyList<LabRevision>>> GetRevisionsAsync(Guid laboratoryId, CancellationToken cancellationToken = default) =>
        Task.FromResult(RepositoryResult<IReadOnlyList<LabRevision>>.Unavailable);
}
