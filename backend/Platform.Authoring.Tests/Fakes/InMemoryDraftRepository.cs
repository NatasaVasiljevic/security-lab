using Platform.Authoring.Application;
using Platform.Authoring.Domain;

namespace Platform.Authoring.Tests.Fakes;

/// <summary>
/// Test double with the same contract as a real store: it keeps and returns copies
/// (never the caller's instance), rejects duplicate ids and rejects stale saves.
/// Failures are returned as results, like in the real stores.
/// </summary>
public sealed class InMemoryDraftRepository : IDraftRepository
{
    private readonly Dictionary<Guid, LabDraft> _store = new();

    public int Count => _store.Count;

    public LabDraft? Peek(Guid id) =>
        _store.TryGetValue(id, out var d) && Copy(d) is AuthoringResult<LabDraft>.Success { value: var copy } ? copy : null;

    public Task<AuthoringResult<LabDraft>> GetAsync(Guid id, CancellationToken ct = default) =>
        Task.FromResult(_store.TryGetValue(id, out var d)
            ? Copy(d)
            : new AuthoringResult<LabDraft>.Failure(AuthoringErrorCodes.NotFound));

    public Task<AuthoringResult<IReadOnlyList<LabDraft>>> ListByOwnerAsync(Guid ownerId, CancellationToken ct = default)
    {
        var copies = _store.Values.Where(draft => draft.OwnerId == ownerId).OrderBy(draft => draft.Id).Select(Copy);

        return Task.FromResult(AuthoringResults.Collect(copies));
    }

    public Task<AuthoringResult> AddAsync(LabDraft draft, CancellationToken ct = default)
    {
        //ids and lab ids are unique, like the primary key and the unique index in PostgreSQL
        if (_store.ContainsKey(draft.Id) || _store.Values.Any(stored => stored.LabId == draft.LabId))
            return Task.FromResult<AuthoringResult>(new AuthoringResult.Failure(AuthoringErrorCodes.Conflict));

        if (Copy(draft) is not AuthoringResult<LabDraft>.Success { value: var copy })
            return Task.FromResult<AuthoringResult>(new AuthoringResult.Failure(AuthoringErrorCodes.InvalidId));

        _store[draft.Id] = copy;
        return Task.FromResult<AuthoringResult>(new AuthoringResult.Success());
    }

    public Task<AuthoringResult> SaveAsync(LabDraft draft, int previousVersion, CancellationToken ct = default)
    {
        if (!_store.TryGetValue(draft.Id, out var stored))
            return Task.FromResult<AuthoringResult>(new AuthoringResult.Failure(AuthoringErrorCodes.NotFound));
        if (stored.Version != previousVersion)
            return Task.FromResult<AuthoringResult>(new AuthoringResult.Failure(AuthoringErrorCodes.Conflict));
        if (Copy(draft) is not AuthoringResult<LabDraft>.Success { value: var copy })
            return Task.FromResult<AuthoringResult>(new AuthoringResult.Failure(AuthoringErrorCodes.InvalidId));

        _store[draft.Id] = copy;
        return Task.FromResult<AuthoringResult>(new AuthoringResult.Success());
    }

    private static AuthoringResult<LabDraft> Copy(LabDraft d) =>
        LabDraft.Rehydrate(d.Id, d.OwnerId, d.SourceTemplateId, d.Status, d.Content, d.Version, d.LabId);
}
