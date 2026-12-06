using Microsoft.Extensions.DependencyInjection.Extensions;
using Platform.Access.Middleware;
using Platform.Access.Composition;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Api.Modules.Laboratories.Api;
using Platform.Api.Modules.Laboratories.Application;
using Platform.Api.Modules.Laboratories.Infrastructure;
using Platform.LabMetadata;
using Platform.LaboratoryPersistence.Application;

namespace Platform.Api.Modules.Laboratories;

public static class LaboratoriesModule
{
   // Registracija servisa modula
    public static IServiceCollection AddLaboratories(this IServiceCollection services, IHostEnvironment environment,
        IConfiguration? configuration = null)
    {
        services.AddHttpContextAccessor();

        // LAB-01 API: skladiste i slucajevi upotrebe.
        // KT1: skladiste u memoriji (singleton, podaci nestaju posle restarta).
        // KT2: ovde se registruje PostgreSQL implementacija istog ILaboratoryRepository.
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<ILaboratoryRepository, InMemoryLaboratoryRepository>();
        services.AddScoped<LaboratoryService>();
        // LAB-03 (KT2): odbijanja u centralni audit; IAuditWriter registruje AddAudit u Program.cs.
        services.AddScoped<ILabAccessAudit, AuditLabAccessAudit>();
        services.AddScoped<ILaboratoryMutationAudit, AuditLaboratoryMutationAudit>();
        services.TryAddScoped<ILaboratoryListing>(provider => provider.GetRequiredService<ILaboratoryRepository>());
        services.AddScoped<LaboratoryReadAccess>();
        services.AddScoped<LaboratorySearchAccess>();
        services.AddScoped(provider => new LaboratorySearchService(
            provider.GetRequiredService<LaboratorySearchAccess>(),
            provider.GetRequiredService<ILogger<LaboratorySearchService>>(),
            ResolveSearchMetadata(provider)));
        services.AddScoped(provider => new LaboratorySearchOptionsService(
            provider.GetRequiredService<LaboratorySearchAccess>(),
            ResolveSearchMetadata(provider)));

        // LAB-01 demo podaci (KT2): samo Development i samo kad je LabDemo:Enabled (launch profil), kao LAB-05 demo.
        if (environment.IsDevelopment() && configuration?.GetValue<bool>(LaboratoryDemoSeed.EnabledSetting) == true)
        {
            services.AddHostedService<LaboratoryDemoSeed>();
        }

        var accessDevelopmentSourcesEnabled =
            environment.IsDevelopment() &&
            string.Equals(
                configuration?[AccessDevelopmentServiceCollectionExtensions.DevelopmentSourcesKey],
                "true",
                StringComparison.OrdinalIgnoreCase);

        if (environment.IsDevelopment() && !accessDevelopmentSourcesEnabled)
        {
            // Metadata routes use the central course-role policy. Bridge only the local demo
            // membership/resource sources unless ACC-08's complete development source bundle is enabled.
            services.TryAddSingleton<Platform.Access.Contracts.IMembershipReader, DevelopmentLaboratoryMembershipReader>();
        }

        if (!(environment.IsDevelopment() && accessDevelopmentSourcesEnabled))
        {
            services.AddSingleton<LaboratoryResourceAccessResolver>();
            services.TryAddSingleton<Platform.Access.Contracts.IResourceDescriptorResolver>(sp =>
                sp.GetRequiredService<LaboratoryResourceAccessResolver>());
            services.AddSingleton<Platform.Access.Contracts.IResourceAttributeResolver>(sp =>
                sp.GetRequiredService<LaboratoryResourceAccessResolver>());
        }
        if (!string.IsNullOrWhiteSpace(configuration?.GetConnectionString("Authoring")))
        {
            services.TryAddScoped<ILaboratoryMetadataRepository, PersistentMetadataRepository>();
        }
        else if (environment.IsDevelopment())
        {
            services.TryAddSingleton<
                ILaboratoryMetadataRepository,
                InMemoryLaboratoryMetadataRepository>();
            services.TryAddScoped<ILaboratoryMetadataStore, MetadataCatalogStore>();
        }

        // LAB rute koriste pravu IDN sesiju (kao katalog i LAB-07).
        // Fake (X-Test-User) samo kad ga test izricito ukljuci, i samo u Development rezimu.
        bool useTestIdentity = environment.IsDevelopment()
            && configuration?.GetValue<bool>("Laboratories:UseTestIdentity") == true;

        if (useTestIdentity)
        {
            services.AddScoped<IIdentityContext, FakeIdentityContext>();
            services.AddSingleton<IAccessDecision, FakeAccessDecision>();
        }
        else
        {
            services.AddScoped<IIdentityContext, SessionLabIdentityContext>();
            services.AddSingleton<IAccessDecision, SessionAccessDecision>();
        }

        AddLaboratoryAccess(services);

        return services;
    }

    private static ILaboratoryMetadataReader? ResolveSearchMetadata(IServiceProvider provider) =>
        provider.GetService<ILaboratoryMetadataReader>() ?? provider.GetService<ILaboratoryMetadataStore>();

    // #185: radnje i politika za centralni ACC-05 middleware. Mora pre AddAccessControl()
    // (na grani ACC-05 se AddLaboratories poziva pre njega; main tu registraciju jos ne proverava).
    private static void AddLaboratoryAccess(IServiceCollection services)
    {
        foreach (string action in LabActions.All)
        {
            services.AddAccessAction<LaboratoryAccessPolicy>(
                new ActionDefinition(action, ActionScope.Authenticated, null, false));
        }

        // Dekorator oko trenutno registrovanog provajdera subjekta (ili anonimnog, ako ga jos nema).
        ServiceDescriptor? original = services.LastOrDefault(d => d.ServiceType == typeof(IAccessSubjectProvider));
        if (original is not null)
        {
            services.Remove(original);
        }

        services.AddScoped<IAccessSubjectProvider>(sp =>
            new LaboratorySubjectProvider(
                CreateInnerSubjectProvider(sp, original),
                sp.GetRequiredService<IHostEnvironment>()));
    }

    private static IAccessSubjectProvider CreateInnerSubjectProvider(IServiceProvider sp, ServiceDescriptor? original) =>
        original switch
        {
            null => new AnonymousAccessSubjectProvider(),
            { ImplementationInstance: IAccessSubjectProvider instance } => instance,
            { ImplementationFactory: { } factory } => (IAccessSubjectProvider)factory(sp),
            _ => (IAccessSubjectProvider)ActivatorUtilities.CreateInstance(sp, original.ImplementationType!),
        };

    public static IEndpointRouteBuilder MapLaboratories(this IEndpointRouteBuilder app)
    {
        app.MapLaboratoriesEndpoints();

        app.MapLaboratoryMetadataEndpoints();

        return app;
    }


}
