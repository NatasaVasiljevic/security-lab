using System.Collections.Frozen;
using System.Runtime.CompilerServices;
using Platform.Access.Contracts;
using Platform.Access.Domain.Models;

namespace Platform.Api.Modules.Access.Integration;

public sealed class AttemptResourceAttributeResolver(
    IServiceScopeFactory scopes, AttemptReviewAuthorization reviewAuthorization) : IResourceAttributeResolver
{
    internal const string AttemptType = "attempt";
    private readonly ConditionalWeakTable<ResourceRef, SnapshotLoad> snapshots = new();
    private readonly object snapshotGate = new();

    public string ResourceType => AttemptType;

    public async ValueTask<ResourceDescriptor?> ResolveAsync(ResourceRef resource, CancellationToken ct)
    {
        var snapshot = await LoadSnapshotAsync(resource, ct);
        reviewAuthorization.Record(resource, snapshot);
        if (snapshot is null) return null;

        var attributes = new Dictionary<string, AttributeValue>
        {
            [nameof(AttemptSnapshot.Version)] = AttributeValue.Of(snapshot.Version)
        }.ToFrozenDictionary(StringComparer.Ordinal);
        return new(AttemptType, resource.Id, snapshot.CourseId, snapshot.OwnerId, snapshot.State.ToString(), attributes);
    }

    internal async ValueTask<AttemptSnapshot?> LoadSnapshotAsync(ResourceRef resource, CancellationToken ct)
    {
        if (resource.Type != AttemptType || !Guid.TryParse(resource.Id, out var id) || id == Guid.Empty)
            return null;

        SnapshotLoad load;
        lock (snapshotGate)
        {
            if (!snapshots.TryGetValue(resource, out load!))
            {
                load = new(LoadSnapshotCoreAsync(id, ct).AsTask());
                snapshots.Add(resource, load);
            }
        }

        return await load.Task.ConfigureAwait(false);
    }

    internal void ReleaseSnapshot(ResourceRef resource)
    {
        lock (snapshotGate)
            snapshots.Remove(resource);
    }

    private async ValueTask<AttemptSnapshot?> LoadSnapshotCoreAsync(Guid id, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var result = await scope.ServiceProvider.GetRequiredService<HttpAttemptStore>().FindAttemptAsync(id, ct);
        return result is { Status: PortStatus.Ok, Value: { } snapshot } ? snapshot : null;
    }

    private sealed record SnapshotLoad(Task<AttemptSnapshot?> Task);
}
