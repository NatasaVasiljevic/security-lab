using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Platform.Audit.Application;
using Platform.Audit.Application.CourseView;
using Platform.Audit.Contracts;
using Platform.Audit.Infrastructure.AspNet;
using Platform.Audit.Infrastructure.Persistence;

namespace Platform.Audit.Composition;

public static class CourseAuditViewQueryServiceCollectionExtensions
{
    /// <summary>
    /// Adds the S-15 protected query without mapping an endpoint. Requires the existing Audit
    /// persistence/writer, Access decision and trusted subject provider, and S-10 correlation.
    /// Only ICourseAuditViewQueryService is published; S-07 stays an internal concrete stage.
    /// S-14 must query through this port and remove its separate view recorder before integration.
    /// </summary>
    public static IServiceCollection AddCourseAuditViewQueries(this IServiceCollection services)
    {
        if (services.Any(item => item.ServiceType == typeof(ICourseAuditQueryService)))
        {
            // Startup configuration error, not a request-time/business exception (#336).
            throw new InvalidOperationException(
                "Do not publish the unprotected S-07 ICourseAuditQueryService. Use ICourseAuditViewQueryService instead.");
        }

        services.AddHttpContextAccessor();
        services.AddLogging();
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<CourseAuditQueryNormalizer>();
        services.TryAddScoped<ICourseAuditEventReader, PostgresCourseAuditEventReader>();
        services.TryAddScoped<CourseAuditQueryService>();
        services.TryAddScoped<ICourseAuditViewContextProvider, HttpCourseAuditViewContextProvider>();
        services.TryAddScoped<ICourseAuditViewQueryService, CourseAuditViewQueryService>();
        return services;
    }
}
