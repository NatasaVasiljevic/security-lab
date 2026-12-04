using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Platform.Access.Contracts;
using Platform.Access.Domain.Enums;
using Platform.Access.Infrastructure.Development;
using Platform.Access.Infrastructure.Membership;
using Platform.Access.Infrastructure.Resources;

namespace Platform.Access.Composition;

public static class AccessDevelopmentServiceCollectionExtensions
{
    
    public const string DevelopmentSourcesKey = "Access:DevelopmentSources";

    
    public static IServiceCollection AddAccessDevelopmentSources(
        this IServiceCollection services, IHostEnvironment environment, IConfiguration configuration) =>
        AccessServiceCollectionExtensions.RecordFailure(services,
            services.TryAddAccessDevelopmentSources(environment, configuration));

    public static AccessResult TryAddAccessDevelopmentSources(
        this IServiceCollection services, IHostEnvironment environment, IConfiguration configuration)
    {
        if (services is null || environment is null || configuration is null)
        {
            return AccessResult.Failure(AccessErrorCode.InvalidInput,
                "Development sources require services, an environment and configuration.");
        }

        if (!environment.IsDevelopment() || !IsEnabled(configuration))
        {
            return AccessResult.Success;
        }

        if (services.IsReadOnly || HasResourceSourceRegistration(services))
        {
            return AccessResult.Failure(AccessErrorCode.InvalidConfiguration,
                $"Development resource sources cannot be combined with registered resource sources. " +
                $"Disable {DevelopmentSourcesKey} and register the real resource sources instead.");
        }

        var memberships = new InMemoryMembershipReader();
        var resources = new InMemoryResourceDescriptorResolver();
        var seed = AccessDevelopmentSeed.Populate(memberships, resources);
        if (seed.Error is not null)
        {
            return seed;
        }

        var resolvers = AccessDevelopmentSeed.CreateAttributeResolvers();
        if (resolvers.Error is { } error)
        {
            return AccessResult.Failure(error.Code, error.Message);
        }

        services.TryAddSingleton<IMembershipReader>(memberships);
        services.TryAddSingleton<IResourceDescriptorResolver>(resources);
        services.TryAddSingleton<IResourceOwnershipResolver>(resources);

        foreach (var resolver in resolvers.Value!)
        {
            services.AddSingleton<IResourceAttributeResolver>(resolver.ResourceType == "assignment"
                ? new DevelopmentAssignmentAttributeResolver(resolver)
                : resolver);
        }

        return AccessResult.Success;
    }

    private static bool IsEnabled(IConfiguration configuration) =>
        string.Equals(configuration[DevelopmentSourcesKey], "true", StringComparison.OrdinalIgnoreCase);

    private static bool HasResourceSourceRegistration(IServiceCollection services) =>
        services.Any(descriptor =>
            descriptor.ServiceType == typeof(IResourceDescriptorResolver) ||
            descriptor.ServiceType == typeof(IResourceOwnershipResolver) ||
            descriptor.ServiceType == typeof(IResourceAttributeResolver));
}
