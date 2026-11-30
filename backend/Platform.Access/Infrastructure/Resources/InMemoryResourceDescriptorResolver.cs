using Platform.Access.Domain.Enums;
using System.Collections.Concurrent;
using Platform.Access.Contracts;
using Platform.Access.Domain.Models;

namespace Platform.Access.Infrastructure.Resources;

public sealed class InMemoryResourceDescriptorResolver :
    IResourceDescriptorResolver,
    IResourceOwnershipResolver
{
    private readonly ConcurrentDictionary<(string Type, string Id), Guid> resourceCourses = new();
    private readonly ConcurrentDictionary<(string Type, string Id), Guid> resourceOwners = new();

    public AccessResult SetCourse(ResourceRef? resource, Guid courseId)
    {
        if (resource is null)
        {
            return AccessResult.Failure(AccessErrorCode.InvalidInput, "A resource is required.");
        }

        resourceCourses[(resource.Type, resource.Id)] = courseId;
        return AccessResult.Success;
    }

    public bool Remove(ResourceRef? resource)
    {
        if (resource is null)
        {
            return false;
        }

        resourceOwners.TryRemove((resource.Type, resource.Id), out _);
        return resourceCourses.TryRemove((resource.Type, resource.Id), out _);
    }

    public AccessResult SetOwner(ResourceRef? resource, Guid ownerId)
    {
        if (resource is null || ownerId == Guid.Empty)
        {
            return AccessResult.Failure(AccessErrorCode.InvalidInput, "A resource and owner ID are required.");
        }

        resourceOwners[(resource.Type, resource.Id)] = ownerId;
        return AccessResult.Success;
    }

    public ValueTask<Guid?> ResolveCourseIdAsync(
        ResourceRef resource,
        CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return ValueTask.FromCanceled<Guid?>(cancellationToken);
        }

        return ValueTask.FromResult<Guid?>(
            resource is not null && resourceCourses.TryGetValue((resource.Type, resource.Id), out var courseId)
                ? courseId
                : null);
    }

    public ValueTask<Guid?> ResolveOwnerIdAsync(
        ResourceRef resource,
        CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return ValueTask.FromCanceled<Guid?>(cancellationToken);
        }

        return ValueTask.FromResult<Guid?>(
            resource is not null && resourceOwners.TryGetValue((resource.Type, resource.Id), out var ownerId)
                ? ownerId
                : null);
    }
}
