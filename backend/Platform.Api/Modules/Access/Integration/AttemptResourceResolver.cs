using Platform.Access.Contracts;
using Platform.Access.Domain.Models;

namespace Platform.Api.Modules.Access.Integration;

public sealed class AttemptResourceResolver(AttemptResourceResolver.Original original, AttemptResourceAttributeResolver attempts)
    : IResourceDescriptorResolver, IResourceOwnershipResolver, IResourceDecisionScope
{
    private readonly IResourceDescriptorResolver inner = original.Value;

    public IDisposable? BeginDecision(ResourceRef? resource) =>
        resource is { Type: AttemptResourceAttributeResolver.AttemptType } attemptResource
            ? attempts.BeginDecision(attemptResource)
            : null;

    public async ValueTask<Guid?> ResolveCourseIdAsync(ResourceRef resource, CancellationToken ct = default)
        => resource.Type == AttemptResourceAttributeResolver.AttemptType
            ? (await attempts.LoadSnapshotAsync(resource, ct))?.CourseId
            : await inner.ResolveCourseIdAsync(resource, ct);

    public async ValueTask<Guid?> ResolveOwnerIdAsync(ResourceRef resource, CancellationToken ct = default)
        => resource.Type == AttemptResourceAttributeResolver.AttemptType
            ? (await attempts.LoadSnapshotAsync(resource, ct))?.OwnerId :
            inner is IResourceOwnershipResolver owners ? await owners.ResolveOwnerIdAsync(resource, ct) : null;

    public sealed class Original(IResourceDescriptorResolver value, bool ownsValue) : IDisposable
    {
        public IResourceDescriptorResolver Value => value;
        public void Dispose() { if (ownsValue) (Value as IDisposable)?.Dispose(); }
    }
}
