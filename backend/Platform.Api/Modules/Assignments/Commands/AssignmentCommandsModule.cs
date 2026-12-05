// ASN-04 / ASN-06 TIM 15 (member 5: audit and API)
using Microsoft.Extensions.DependencyInjection.Extensions;
using Platform.Access.Composition;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Access.Middleware;
using Platform.Assignments.Application;
using Platform.Assignments.Contracts;
using Platform.Identity.Interfaces.Sessions;

namespace Platform.Api.Modules.Assignments.Commands;

/// <summary>
/// Host composition of the two assignment commands:
/// <list type="bullet">
/// <item>ASN-04 POST /api/assignments/{id}/attempts (AssignmentAttemptsController -> StartAttemptService)</item>
/// <item>ASN-06 POST /api/assignments/{id}/deadline-extensions (DeadlineExtensionsController -> ExtendDeadlineService)</item>
/// </list>
/// Must run after AddAssignments (ASN-05 registers ICourseEnrollmentCheck, IGroupMembership and the repository)
/// and before AddAccessControl(), which freezes the catalog of actions and policies.
/// </summary>
public static class AssignmentCommandsModule
{
    public static IServiceCollection AddAssignmentCommands(
        this IServiceCollection services,
        IHostEnvironment? environment = null)
    {
        services.AddAccessAction<AssignmentAttemptStartPolicy>(
            new ActionDefinition(AssignmentCommandActions.AttemptStart, ActionScope.Authenticated, null, false));

        services.AddAccessAction<AssignmentDeadlineExtendPolicy>(
            new ActionDefinition(AssignmentCommandActions.DeadlineExtend, ActionScope.Authenticated, null, false));

        // Decorator around the current subject provider, same pattern as ASN-05.
        var original = services.LastOrDefault(d => !d.IsKeyedService && d.ServiceType == typeof(IAccessSubjectProvider));
        if (original is not null)
        {
            services.Remove(original);
        }

        services.AddScoped<IAccessSubjectProvider>(sp =>
            new AssignmentCommandSubjectProvider(
                CreateInner(sp, original),
                sp.GetRequiredService<ISessionManager>()));

        // Audit (member 5): one adapter for both use cases; actor, time and correlation from the server context.
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<AssignmentRequestActor>();
        services.AddScoped<AssignmentAuditWriter>();
        services.AddScoped<IAssignmentAuditWriter>(sp => sp.GetRequiredService<AssignmentAuditWriter>());
        services.AddScoped<IDeadlineExtensionAuditWriter>(sp => sp.GetRequiredService<AssignmentAuditWriter>());

        // Member 4 (done by Team 16 with Team 15's consent): an active student of the course, from the central
        // membership source (EnrollmentStartAttemptAuthorization, fail closed).
        services.TryAddScoped<IStartAttemptAuthorization, EnrollmentStartAttemptAuthorization>();

        // Member 1 (done by Team 16 with Team 15's consent): in-memory attempt store, Development only.
        // Every other environment keeps UnavailableAttemptStore (503) until the database store exists.
        if (environment?.IsDevelopment() == true)
        {
            services.TryAddSingleton<DevelopmentAttemptStore>();
            services.TryAddSingleton<IAttemptStore>(sp => sp.GetRequiredService<DevelopmentAttemptStore>());

            // Read-only: no individual deadlines, so the ASN-02 list does not fail; saving still answers 503.
            services.TryAddSingleton<IDeadlineExtensionStore, DevelopmentDeadlineExtensionStore>();
        }

        // Fail-closed defaults until members 1 and 4 register the real adapters (see FailClosedAssignmentPorts).
        services.TryAddScoped<IDeadlineExtensionAuthorization, DenyAllDeadlineExtensionAuthorization>();
        services.TryAddSingleton<IAttemptStore, UnavailableAttemptStore>();
        services.TryAddSingleton<IDeadlineExtensionStore, UnavailableDeadlineExtensionStore>();

        // Use cases of members 2 and 3, unchanged.
        services.TryAddScoped<StartAttemptService>();
        services.TryAddScoped<ExtendDeadlineService>();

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
