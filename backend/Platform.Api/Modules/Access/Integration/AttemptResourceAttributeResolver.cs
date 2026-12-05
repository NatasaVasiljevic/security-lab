using System.Collections.Frozen;
using Platform.Access.Contracts;
using Platform.Access.Domain.Models;

namespace Platform.Api.Modules.Access.Integration;

public sealed class AttemptResourceAttributeResolver(
    IServiceScopeFactory scopes, AttemptReviewAuthorization reviewAuthorization) : IResourceAttributeResolver
{
    internal const string AttemptType = "attempt";
    private readonly AsyncLocal<DecisionSnapshot?> current = new();

    internal IDisposable BeginDecision(ResourceRef resource)
    {
        var previous = current.Value;
        current.Value = new DecisionSnapshot(resource);
        return new DecisionScope(current, previous);
    }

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

        var decision = current.Value;
        if (decision is not null && ReferenceEquals(decision.Resource, resource))
        {
            decision.Load ??= LoadSnapshotCoreAsync(id, ct).AsTask();
            return await decision.Load;
        }

        return await LoadSnapshotCoreAsync(id, ct);
    }

    private async ValueTask<AttemptSnapshot?> LoadSnapshotCoreAsync(Guid id, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var result = await scope.ServiceProvider.GetRequiredService<HttpAttemptStore>().FindAttemptAsync(id, ct);
        return result is { Status: PortStatus.Ok, Value: { } snapshot } ? snapshot : null;
    }

    private sealed class DecisionSnapshot(ResourceRef resource)
    {
        public ResourceRef Resource { get; } = resource;
        public Task<AttemptSnapshot?>? Load { get; set; }
    }

    private sealed class DecisionScope(
        AsyncLocal<DecisionSnapshot?> current, DecisionSnapshot? previous) : IDisposable
    {
        public void Dispose() => current.Value = previous;
    }
}
