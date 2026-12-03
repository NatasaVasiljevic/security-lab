using Platform.Access.Domain.Enums;
using Platform.Access.Contracts;

namespace Platform.Api.Security.AccessAudit;

public static class AccessAuditRegistration
{
    public static AccessResult AddCentralAccessAudit(this IServiceCollection services)
    {
        if (services is null || services.IsReadOnly || services.Any(descriptor => descriptor.ServiceType == typeof(IAccessAuditWriter)))
        {
            return AccessResult.Failure(AccessErrorCode.RegistrationClosed,
                "An access audit writer is already registered. Call AddCentralAccessAudit once, before AddAccessControl.");
        }

        services.AddSingleton<IAccessDeniedAuditMapper, AccessDeniedAuditMapper>();
        services.AddSingleton<IAccessAuditWriter, CentralAccessAuditWriter>();
        return AccessResult.Success;
    }
}
