using Platform.Access.Contracts;
using Platform.Access.Domain.Models;

namespace Platform.Api.Modules.Access.Integration;

public sealed class AttemptResourceResolver(AttemptResourceResolver.Original original, AttemptResourceAttributeResolver attempts)
    : IResourceDescriptorResolver, IResourceOwnershipResolver
{
    private readonly IResourceDescriptorResolver inner = original.Value;

    public async ValueTask<Guid?> ResolveCourseIdAsync(ResourceRef resource, CancellationToken ct = default)
    {
        if (resource.Type != AttemptResourceAttributeResolver.AttemptType)
            return await inner.ResolveCourseIdAsync(resource, ct);

        try
        {
            return (await attempts.LoadSnapshotAsync(resource, ct))?.CourseId;
        }
        finally
        {
            attempts.ReleaseSnapshot(resource);
        }
    }

    public async ValueTask<Guid?> ResolveOwnerIdAsync(ResourceRef resource, CancellationToken ct = default)
    {
        if (resource.Type != AttemptResourceAttributeResolver.AttemptType)
            return inner is IResourceOwnershipResolver owners
                ? await owners.ResolveOwnerIdAsync(resource, ct)
                : null;

        var snapshot = await attempts.LoadSnapshotAsync(resource, ct);
        if (snapshot is null || snapshot.OwnerId == Guid.Empty)
            attempts.ReleaseSnapshot(resource);

        return snapshot?.OwnerId;
    }

    public sealed class Original(IResourceDescriptorResolver value, bool ownsValue) : IDisposable
    {
        public IResourceDescriptorResolver Value => value;
        public void Dispose() { if (ownsValue) (Value as IDisposable)?.Dispose(); }
    }
}
