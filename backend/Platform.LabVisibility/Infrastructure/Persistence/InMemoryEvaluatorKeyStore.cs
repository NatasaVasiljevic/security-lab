using System.Collections.Concurrent;
using Platform.LabVisibility.Contracts;
using Platform.LabVisibility.Domain;

namespace Platform.LabVisibility.Infrastructure.Persistence;

public sealed class InMemoryEvaluatorKeyStore : IEvaluatorKeyStore, IEvaluatorKeyCoverage
{
    private readonly ConcurrentDictionary<Guid, EvaluatorKey> keys = new();

    public ValueTask<EvaluatorKey?> GetAsync(Guid labId, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(keys.TryGetValue(labId, out var key) ? key : null);

    // T27, opcija (b) iz plana tima: InMemory skladište ne zna stanje laboratorije i ne daje garanciju
    // za istovremenu objavu i upis ključa. Stanje proverava SaveEvaluatorKey pre upisa, a zaštitu pod
    // lock-om daje EfEvaluatorKeyStore (dokaz: PostgreSQL testovi). InMemory služi za testove i rad bez baze.
    public ValueTask<LabVisibilityResult> SaveAsync(EvaluatorKey key, CancellationToken cancellationToken = default)
    {
        keys[key.LabId] = key;
        return ValueTask.FromResult(LabVisibilityResult.Ok);
    }

    // AUT-07 (KT2): samo ID-jevi zadataka, bez odgovora.
    public ValueTask<IReadOnlySet<string>> GetCoveredTaskIdsAsync(
        Guid labId,
        CancellationToken cancellationToken = default)
    {
        IReadOnlySet<string> taskIds = keys.TryGetValue(labId, out var key)
            ? key.Answers.Select(answer => answer.TaskId).ToHashSet(StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);

        return ValueTask.FromResult(taskIds);
    }
}
