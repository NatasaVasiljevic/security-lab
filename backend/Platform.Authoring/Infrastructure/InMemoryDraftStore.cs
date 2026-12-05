using System.Collections.Concurrent;
using Platform.Authoring.Application;
using Platform.Authoring.Domain;

namespace Platform.Authoring.Infrastructure;

/// <summary>
/// In-memory drafts: they disappear when the application stops. It is the default store when no PostgreSQL
/// connection is configured. It keeps and returns copies (never the caller's instance), rejects duplicate ids
/// and rejects stale saves, like a real store. Failures are results, never exceptions.
/// </summary>
public sealed class InMemoryDraftStore : IDraftRepository
{
    private readonly ConcurrentDictionary<Guid, LabDraft> _store = new();
    private readonly object _writeLock = new();

    public int Count => _store.Count;

    public Task<AuthoringResult<LabDraft>> GetAsync(Guid id, CancellationToken ct = default) =>
        Task.FromResult(_store.TryGetValue(id, out var draft)
            ? Copy(draft)
            : new AuthoringResult<LabDraft>.Failure(AuthoringErrorCodes.NotFound));

    public Task<AuthoringResult<IReadOnlyList<LabDraft>>> ListByOwnerAsync(Guid ownerId, CancellationToken ct = default)
    {
        var copies = _store.Values.Where(draft => draft.OwnerId == ownerId).OrderBy(draft => draft.Id).Select(Copy);

        return Task.FromResult(AuthoringResults.Collect(copies));
    }

    public Task<AuthoringResult> AddAsync(LabDraft draft, CancellationToken ct = default)
    {
        if (Copy(draft) is not AuthoringResult<LabDraft>.Success { value: var copy })
            return Task.FromResult<AuthoringResult>(new AuthoringResult.Failure(AuthoringErrorCodes.InvalidId));

        //one draft per laboratory: the lab id is unique, like the unique index in PostgreSQL
        lock (_writeLock)
        {
            if (_store.Values.Any(stored => stored.LabId == draft.LabId) || !_store.TryAdd(draft.Id, copy))
                return Task.FromResult<AuthoringResult>(new AuthoringResult.Failure(AuthoringErrorCodes.Conflict));
        }

        return Task.FromResult<AuthoringResult>(new AuthoringResult.Success());
    }

    public Task<AuthoringResult> SaveAsync(LabDraft draft, int previousVersion, CancellationToken ct = default)
    {
        if (Copy(draft) is not AuthoringResult<LabDraft>.Success { value: var copy })
            return Task.FromResult<AuthoringResult>(new AuthoringResult.Failure(AuthoringErrorCodes.InvalidId));

        lock (_writeLock)
        {
            if (!_store.TryGetValue(draft.Id, out var stored))
                return Task.FromResult<AuthoringResult>(new AuthoringResult.Failure(AuthoringErrorCodes.NotFound));
            if (stored.Version != previousVersion)
                return Task.FromResult<AuthoringResult>(new AuthoringResult.Failure(AuthoringErrorCodes.Conflict));
            _store[draft.Id] = copy;
        }

        return Task.FromResult<AuthoringResult>(new AuthoringResult.Success());
    }

    private static AuthoringResult<LabDraft> Copy(LabDraft d) =>
        LabDraft.Rehydrate(d.Id, d.OwnerId, d.SourceTemplateId, d.Status, d.Content, d.Version, d.LabId);
}
