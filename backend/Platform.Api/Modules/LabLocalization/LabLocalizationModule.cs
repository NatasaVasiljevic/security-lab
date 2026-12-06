using Microsoft.Extensions.DependencyInjection.Extensions;
using Platform.Access.Composition;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Api.Modules.LabLocalization.Infrastructure;
using Platform.LabLocalization.Application;
using Platform.LabLocalization.Infrastructure;
using Platform.LabLocalization.Infrastructure.Persistence;

namespace Platform.Api.Modules.LabLocalization;

public static class LabLocalizationModule
{
    /// <summary>Isti connection string kao REV revizije: prevod pripada tačno jednoj reviziji.</summary>
    public const string ConnectionStringName = "Laboratories";

    public static IServiceCollection AddLabLocalizationModule(this IServiceCollection services)
    {
        services
            .AddAccessAction<LabLocalizationEntryPolicy>(new ActionDefinition(
                LabLocalizationActions.Entry, ActionScope.Authenticated, null, false))
            .AddAccessAction<LabContentReadPolicy>(new ActionDefinition(
                LabLocalizationActions.Read, ActionScope.Course, LabLocalizationActions.LaboratoryResource, false))
            .AddAccessAction<LabTranslationPolicy>(new ActionDefinition(
                LabLocalizationActions.Translate, ActionScope.Course, LabLocalizationActions.RevisionResource, true));

        // Skladište se bira pri razrešavanju, iz konačne konfiguracije (i testovi je zadaju naknadno):
        // sa ConnectionStrings:Laboratories prevodi su u PostgreSQL-u (šema lab_localization);
        // bez nje memorija samo u Development/Testing, a inače odbijajuće skladište (503 pri upisu).
        services.TryAddSingleton<IDraftRevisionLock, RevisionDraftLock>();
        services.TryAddSingleton<InMemoryLabLocalizationRepository>();
        services.TryAddSingleton<UnavailableLabLocalizationRepository>();
        services.TryAddScoped<ILabLocalizationRepository>(provider =>
        {
            var connectionString = provider.GetRequiredService<IConfiguration>().GetConnectionString(ConnectionStringName);
            if (!string.IsNullOrWhiteSpace(connectionString))
            {
                return new PostgresLabLocalizationRepository(connectionString, provider.GetRequiredService<TimeProvider>(),
                    provider.GetRequiredService<IDraftRevisionLock>());
            }

            var environment = provider.GetRequiredService<IHostEnvironment>();
            return environment.IsDevelopment() || environment.IsEnvironment("Testing")
                ? provider.GetRequiredService<InMemoryLabLocalizationRepository>()
                : provider.GetRequiredService<UnavailableLabLocalizationRepository>();
        });
        services.TryAddSingleton<ILabRevisionReader, StoredLabRevisionReader>();
        services.TryAddScoped<ILocalizationAccess, AccessDecisionLocalizationAccess>();
        services.TryAddScoped<ILocalizationAudit, AuditLocalizationAudit>();

        services.AddScoped<GetLabContent>();
        services.AddScoped<AddLabLocalization>();

        return services;
    }

    public static IEndpointRouteBuilder MapLabLocalizationModule(this IEndpointRouteBuilder app)
    {
        app.MapLabLocalizationEndpoints();
        return app;
    }

    /// <summary>
    /// Development: napravi ili dopuni šemu lab_localization kad postoji ConnectionStrings:Laboratories.
    /// Ne menja tabele drugih timova. Neuspeh (baza nije pokrenuta) se samo zapiše u log.
    /// </summary>
    public static async Task MigrateLabLocalizationForDevelopmentAsync(this WebApplication app, CancellationToken ct)
    {
        var connectionString = app.Configuration.GetConnectionString(ConnectionStringName);
        if (!app.Environment.IsDevelopment() || string.IsNullOrWhiteSpace(connectionString))
        {
            return;
        }

        try
        {
            await PostgresLabLocalizationRepository.MigrateAsync(connectionString, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            app.Logger.LogWarning("LAB-07 schema lab_localization was not migrated ({ErrorType}).", ex.GetType().Name);
        }
    }
}
