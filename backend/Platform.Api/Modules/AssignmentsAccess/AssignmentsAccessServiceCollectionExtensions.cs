using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Platform.Assignments.Contracts;

namespace Platform.Api.Modules.AssignmentsAccess;

// ASN-04 / ASN-06 TIM 15
public static class AssignmentsAccessServiceCollectionExtensions
{
    /// <summary>
    /// Registers the authorization adapters for the Assignments module. Requires AddAccessControl()
    /// and the Identity module (IAccountStatusReader) to be registered. The adapters are scoped because
    /// the account reader uses a scoped database context.
    /// Call it after AddAssignments and before AddAssignmentCommands.
    /// </summary>
    public static IServiceCollection AddAssignmentsAccess(this IServiceCollection services)
    {
        services.AddScoped<IAccountStateReader, IdentityAccountStateReader>();
        services.AddScoped<IDeadlineExtensionAuthorization, AccessDeadlineExtensionAuthorization>();
        services.AddScoped<IStartAttemptAuthorization, AccessStartAttemptAuthorization>();
        // ASN-05 (AddAssignments) already registers an equivalent ICourseEnrollmentCheck; keep it.
        services.TryAddScoped<ICourseEnrollmentCheck, MembershipCourseEnrollmentCheck>();
        return services;
    }
}