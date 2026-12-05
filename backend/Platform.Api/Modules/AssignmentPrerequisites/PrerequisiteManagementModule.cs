using Microsoft.Extensions.DependencyInjection.Extensions;
using Platform.Access.Composition;
using Platform.Access.Contracts;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Access.Middleware;
using Platform.AssignmentOverview.Infrastructure;
using Platform.AssignmentPrerequisites.Application;
using Platform.Identity.Interfaces.Sessions;
using Platform.LabVisibility.Infrastructure.Membership;
using LabVisibilityCourseRole = Platform.LabVisibility.Contracts.CourseRole;

namespace Platform.Api.Modules.AssignmentPrerequisites;

public static class PrerequisiteManagementModule
{
    /// <summary>
    /// ASN-07: API nastavnika za preduslove. Mora pre AddAccessControl() (katalog radnji se tada zaključava)
    /// i posle AddMyAssignments() (skladište preduslova i dodele u Developmentu).
    /// </summary>
    public static IServiceCollection AddAssignmentPrerequisiteManagement(
        this IServiceCollection services,
        IHostEnvironment environment)
    {
        services.AddAccessAction<PrerequisiteManagementPolicy>(new ActionDefinition(
            PrerequisiteManagementActions.Manage,
            ActionScope.Course,
            PrerequisiteManagementActions.ResourceType,
            IsPrivileged: true));

        var original = services.LastOrDefault(d => d.ServiceType == typeof(IAccessSubjectProvider));
        if (original is not null)
        {
            services.Remove(original);
        }

        services.AddScoped<IAccessSubjectProvider>(sp =>
            new PrerequisiteManagementSubjectProvider(
                CreateInner(sp, original),
                sp.GetRequiredService<ISessionManager>()));

        if (environment.IsDevelopment())
        {
            // Isto skladište koje čitaju lista i provera pri startu, pa nova veza odmah važi.
            services.TryAddSingleton(TimeProvider.System);
            services.TryAddScoped<AssignmentPrerequisiteCatalog>();
            services.AddScoped<IPrerequisiteManagement, PrerequisiteManagementService>();
        }
        else
        {
            services.AddScoped<IPrerequisiteManagement, UnavailablePrerequisiteManagement>();
        }

        return services;
    }

    /// <summary>ASN-07, samo za Development: razvojni nastavnik predaje oba kursa razvojnog studenta.</summary>
    public static IServiceProvider SeedPrerequisiteManagementDevelopmentTeacher(this IServiceProvider services)
    {
        var memberships = services.GetRequiredService<InMemoryCourseMembership>();

        foreach (var courseId in DevelopmentAssignmentData.TeacherCourses)
        {
            memberships.Set(
                Guid.Parse(courseId),
                Guid.Parse(DevelopmentAssignmentData.TeacherId),
                LabVisibilityCourseRole.Teacher);
        }

        return services;
    }

    private static IAccessSubjectProvider CreateInner(IServiceProvider sp, ServiceDescriptor? original) =>
        original switch
        {
            null => new AnonymousAccessSubjectProvider(),
            { ImplementationInstance: IAccessSubjectProvider instance } => instance,
            { ImplementationFactory: { } factory } => (IAccessSubjectProvider)factory(sp),
            _ => (IAccessSubjectProvider)ActivatorUtilities.CreateInstance(sp, original.ImplementationType!),
        };
}
