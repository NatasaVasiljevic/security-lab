using System.Collections.Frozen;
using Platform.Access.Contracts;
using Platform.Access.Domain.Models;

namespace Platform.Api.Modules.Access.Integration;

public sealed class AttemptResourceAttributeResolver(
    IServiceScopeFactory scopes, AttemptReviewAuthorization reviewAuthorization) : IResourceAttributeResolver
{
    internal const string AttemptType = "attempt";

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

        await using var scope = scopes.CreateAsyncScope();
        var result = await scope.ServiceProvider.GetRequiredService<HttpAttemptStore>().FindAttemptAsync(id, ct);
        return result is { Status: PortStatus.Ok, Value: { } snapshot } ? snapshot : null;
    }
}
