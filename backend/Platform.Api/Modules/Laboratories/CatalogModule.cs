
using Platform.Access.Middleware;
using Platform.Access.Composition;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Api.Modules.Laboratories.Api;
using Platform.Api.Modules.Laboratories.Application;
using Platform.LaboratoryPersistence.Application;

namespace Platform.Api.Modules.Laboratories;

public static class CatalogModule
{
    public static IServiceCollection AddCatalog(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddAccessAction<CatalogReadPolicy>(
            new ActionDefinition(CatalogReadPolicy.ActionId, ActionScope.Authenticated, null, false));

        if (!string.IsNullOrWhiteSpace(
            configuration.GetConnectionString("Authoring")) ||
            services.Any(service => service.ServiceType == typeof(ILaboratoryMetadataStore)))
        {
            services.AddScoped<CatalogService>();
        }

        return services;
    }

        // Sesija se provjerava PRIJE centralnog ACC-05 za katalog i za LAB rute,
    // da bi identitet bio poznat kad centralna provjera trazi subjekta.
    internal static bool RequiresSession(HttpContext context) =>
        context.GetEndpoint()?.Metadata.GetMetadata<IAccessRequirementMetadata>()?.Action
            == CatalogReadPolicy.ActionId
        || LaboratorySubjectProvider.IsLaboratoryRoute(context);

    public static IEndpointRouteBuilder MapCatalog(
        this IEndpointRouteBuilder app,
        IConfiguration configuration)
    {
        // Test hosts can apply configuration after service registration. Only map
        // routes when AddCatalog actually registered their required service.
        if (app.ServiceProvider.GetRequiredService<IServiceProviderIsService>()
            .IsService(typeof(CatalogService)) &&
            app.ServiceProvider.GetRequiredService<IServiceProviderIsService>()
                .IsService(typeof(ILaboratoryMetadataStore)))
        {
            app.MapCatalogEndpoints();
        }

        return app;
    }
}
