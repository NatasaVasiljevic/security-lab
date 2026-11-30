using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Platform.Access.Contracts;

namespace Platform.Access.Middleware;

public static class AccessEndpointExtensions
{
    public static TBuilder RequireAccess<TBuilder>(
        this TBuilder builder,
        string action,
        string? resourceType = null,
        string? idRouteParam = null)
        where TBuilder : IEndpointConventionBuilder
    {
        builder?.WithMetadata(new RequireAccessAttribute(action)
        {
            ResourceType = resourceType,
            IdRouteParam = idRouteParam
        });

        return builder!;
    }

    public static AccessResult ValidateAccessEndpoints(this IEndpointRouteBuilder routes)
    {
        foreach (var source in routes.DataSources)
        {
            foreach (var endpoint in source.Endpoints)
            {
                foreach (var requirement in endpoint.Metadata.GetOrderedMetadata<IAccessRequirementMetadata>())
                {
                    var result = AccessMetadataRules.Validate(requirement);
                    if (result.Error is not null)
                    {
                        return result;
                    }
                }
            }
        }

        return AccessResult.Success;
    }

    [Obsolete(
        "Migration required: replace this marker with exactly one RequireAccess(action) and register its policy before AddAccessControl(). The Access middleware rejects delegation metadata; it never grants or bypasses authorization.",
        false)]
    public static TBuilder DelegateAuthorization<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder
    {
        builder?.WithMetadata(new DelegatedAuthorizationAttribute());
        return builder!;
    }

    [Obsolete(
        "Migration required: replace this marker with RequireAccess(publicAction) and register an explicit policy for that ActionScope.Public action before AddAccessControl(). The Access middleware rejects public metadata; it never grants or bypasses authorization.",
        false)]
    public static TBuilder AllowPublic<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder
    {
        builder?.WithMetadata(new PublicEndpointMetadata());
        return builder!;
    }
}
