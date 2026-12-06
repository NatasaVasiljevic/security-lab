using Microsoft.Extensions.DependencyInjection.Extensions;
using Platform.Access.Composition;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Api.Modules.Laboratories.Application;
using Platform.Competencies.Contracts;

namespace Platform.Api.Modules.Competencies;

public static class CompetenciesModule
{
    // Call once before builder.Build(). Existing ACC/LAB/Identity policies stay unchanged.
    public static IServiceCollection AddPrg04CompetencyOperations(this IServiceCollection services)
    {
        services.AddScoped<Prg04SessionIdentity>();
        services.TryAddScoped<ILaboratoryLookup>(provider => provider.GetRequiredService<ILaboratoryRepository>());
        services.AddScoped<CompetencyLinkAccess>();
        services.AddScoped<CompetencyLinkOwnership>();
        // Resolve optional storage after the operation has checked identity and access.
        services.AddScoped(provider => new CompetencyCatalogService(provider.GetService<ICompetencyCatalog>));
        services.AddScoped(provider => new CompetencyLinkService(
            provider.GetRequiredService<CompetencyLinkAccess>(),
            provider.GetService<ICompetencyCatalog>,
            provider.GetService<ILaboratoryCompetencyStore>));

        // ACC policies are singletons. Each ownership evaluation uses a fresh scope.
        services.AddSingleton(provider => new CompetencyLinkManagePolicy(async (userId, laboratoryId, ct) =>
        {
            await using var scope = provider.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<CompetencyLinkOwnership>()
                .IsOwnerCourseTeacherAsync(userId, laboratoryId, ct);
        }));
        services.AddAccessAction<CompetencyEntryPolicy>(new ActionDefinition(
            CompetencyLinkActions.Entry, ActionScope.Authenticated, null, IsPrivileged: false));
        services.AddAccessAction<CompetencyLinkManagePolicy>(new ActionDefinition(
            CompetencyLinkActions.Manage, ActionScope.Course, "laboratory", IsPrivileged: true));
        return services;
    }
}

