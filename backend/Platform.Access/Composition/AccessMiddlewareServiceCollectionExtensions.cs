using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Platform.Access.Middleware;

namespace Platform.Access.Composition;

public static class AccessMiddlewareServiceCollectionExtensions
{
    public static IServiceCollection AddAccessAspNet(this IServiceCollection services)
    {
        services.TryAddScoped<IAccessSubjectProvider, AnonymousAccessSubjectProvider>();
        return services;
    }
}
