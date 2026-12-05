using Platform.Access.Contracts;
using Platform.Access.Domain.Models;

namespace Platform.Api.Modules.Access.Integration;

public sealed class AttemptResourceResolver(AttemptResourceResolver.Original original, IServiceScopeFactory scopes, AttemptReviewAuthorization review)
    : IResourceDescriptorResolver, IResourceOwnershipResolver
{
    private readonly IResourceDescriptorResolver inner = original.Value;

    public async ValueTask<Guid?> ResolveCourseIdAsync(ResourceRef resource, CancellationToken ct = default)
    {
        if (resource.Type != "attempt") return await inner.ResolveCourseIdAsync(resource, ct);
        var snapshot = await Snapshot(resource, ct);
        review.Record(resource, snapshot);
        return snapshot?.CourseId;
    }
    public async ValueTask<Guid?> ResolveOwnerIdAsync(ResourceRef resource, CancellationToken ct = default)
        => resource.Type == "attempt" ? (await Snapshot(resource, ct))?.OwnerId :
            inner is IResourceOwnershipResolver owners ? await owners.ResolveOwnerIdAsync(resource, ct) : null;
    private async Task<AttemptSnapshot?> Snapshot(ResourceRef resource, CancellationToken ct)
    {
        if (ct.IsCancellationRequested || !Guid.TryParse(resource.Id, out var id) || id == Guid.Empty) return null;
        await using var scope = scopes.CreateAsyncScope();
        var attempts = scope.ServiceProvider.GetService<HttpAttemptStore>();
        if (attempts is null) return null;
        var result = await attempts.FindAttemptAsync(id, ct);
        return result.Status == PortStatus.Ok ? result.Value : null;
    }
    public sealed class Original(IResourceDescriptorResolver value, bool ownsValue) : IDisposable
    {
        public IResourceDescriptorResolver Value => value;
        public void Dispose() { if (ownsValue) (Value as IDisposable)?.Dispose(); }
    }
}
