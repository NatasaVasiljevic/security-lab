using System.Collections.Concurrent;
using System.Collections.Frozen;
using Platform.Access.Contracts;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using ResourceTypeRules = Platform.Access.Domain.ValueObjects.ResourceType;

namespace Platform.Access.Infrastructure.Resources;

public sealed class InMemoryResourceAttributeResolver : IResourceAttributeResolver
{
    private readonly ConcurrentDictionary<string, ResourceDescriptor> descriptors =
        new(StringComparer.Ordinal);

    private InMemoryResourceAttributeResolver(string resourceType) => ResourceType = resourceType;

    public static AccessResult<InMemoryResourceAttributeResolver> Create(string? resourceType) =>
        resourceType is not null && ResourceTypeRules.IsValid(resourceType)
            ? AccessResult<InMemoryResourceAttributeResolver>.Success(new InMemoryResourceAttributeResolver(resourceType))
            : AccessResult<InMemoryResourceAttributeResolver>.Failure(AccessErrorCode.InvalidConfiguration,
                "A valid resolver resource type is required.");

    public string ResourceType { get; }

    public AccessResult Set(ResourceDescriptor? descriptor)
    {
        if (descriptor is null || descriptor.Attributes is null || string.IsNullOrEmpty(descriptor.Id) ||
            !string.Equals(descriptor.Type, ResourceType, StringComparison.Ordinal))
        {
            return AccessResult.Failure(AccessErrorCode.InvalidInput,
                "The resource descriptor requires a matching type, a non-empty ID and attributes.");
        }

        descriptors[descriptor.Id] = descriptor with
        {
            Attributes = descriptor.Attributes.ToFrozenDictionary(StringComparer.Ordinal)
        };
        return AccessResult.Success;
    }

    public ValueTask<ResourceDescriptor?> ResolveAsync(ResourceRef resource, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return ValueTask.FromCanceled<ResourceDescriptor?>(cancellationToken);
        }

        if (resource is null || !string.Equals(resource.Type, ResourceType, StringComparison.Ordinal) ||
            string.IsNullOrEmpty(resource.Id))
        {
            return ValueTask.FromResult<ResourceDescriptor?>(null);
        }

        return ValueTask.FromResult(descriptors.TryGetValue(resource.Id, out var descriptor) ? descriptor : null);
    }
}
