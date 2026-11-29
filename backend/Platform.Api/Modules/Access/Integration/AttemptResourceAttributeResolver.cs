using System.Collections.Frozen;
using Platform.Access.Contracts;
using Platform.Access.Domain.Models;

namespace Platform.Api.Modules.Access.Integration;

public sealed class AttemptResourceAttributeResolver(IServiceScopeFactory scopes) : IResourceAttributeResolver
{
    internal const string AttemptType = "attempt";

    public string ResourceType => AttemptType;

    public async ValueTask<ResourceDescriptor?> ResolveAsync(ResourceRef resource, CancellationToken ct)
    {
        if (resource.Type != AttemptType || !Guid.TryParse(resource.Id, out var id) || id == Guid.Empty)
            return null;

        await using var scope = scopes.CreateAsyncScope();
        var result = await scope.ServiceProvider.GetRequiredService<HttpAttemptStore>().FindAttemptAsync(id, ct);
        if (result is not { Status: PortStatus.Ok, Value: { } snapshot })
            return null;

        return new(AttemptType, resource.Id, snapshot.CourseId, snapshot.OwnerId, snapshot.State.ToString(),
            FrozenDictionary<string, AttributeValue>.Empty);
    }
}
