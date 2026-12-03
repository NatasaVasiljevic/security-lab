using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Platform.Audit.Application;
using Platform.Audit.Application.CourseView;
using Platform.Audit.Contracts;
using Platform.Audit.Endpoints;
using Platform.Audit.Infrastructure.Persistence;

namespace Platform.Audit.Composition;

public static class CourseAuditViewServiceCollectionExtensions
{
    /// <summary>
    /// Course audit endpoint (AUD-06, S-14) with the S-07 query service. Needs <c>AddAudit()</c> (which
    /// registers the <c>audit.events.read</c> policy before <c>AddAccessControl()</c>, ACC-05),
    /// <c>AddAuditPersistence(...)</c> and the Access module; with ValidateOnBuild a missing
    /// prerequisite is a startup error. It registers no Access action or policy itself, so its
    /// position relative to <c>AddAccessControl()</c> does not matter.
    /// The query service is registered only here (agreed with S-07): it does no authorization itself,
    /// so it must not be resolvable in a host without the protected endpoint around it.
    /// </summary>
    public static IServiceCollection AddCourseAuditView(this IServiceCollection services)
    {
        // Singleton like IAccessDecision: no request state is kept.
        services.TryAddSingleton<CourseAuditReadAuthorizer>();

        // Scoped like ITrustedAuditWriter (AuditDbContext); never captured by a singleton.
        services.TryAddScoped<CourseAuditViewRecorder>();

        // SEC-04: per-account limit, one instance for the process. The configuration section is
        // optional, so a host without IConfiguration keeps the defaults.
        services.AddOptions<CourseAuditRateLimitOptions>()
            .Configure<IServiceProvider>((options, provider) =>
                provider.GetService<IConfiguration>()?.GetSection(CourseAuditRateLimitOptions.Section).Bind(options))
            .Validate(options => options.IsValid,
                $"{CourseAuditRateLimitOptions.Section}: PermitLimit must be 1..{CourseAuditRateLimitOptions.MaxPermitLimit} and WindowSeconds 1..{CourseAuditRateLimitOptions.MaxWindowSeconds}.")
            .ValidateOnStart();
        services.TryAddSingleton<CourseAuditRateLimiter>();

        // S-07: the normalizer only needs the clock; the reader and the service use AuditDbContext.
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<CourseAuditQueryNormalizer>();
        services.TryAddScoped<ICourseAuditEventReader, PostgresCourseAuditEventReader>();
        services.TryAddScoped<ICourseAuditQueryService, CourseAuditQueryService>();

        return services;
    }

    /// <summary>
    /// Maps <c>GET /api/courses/{courseId:guid}/audit-events</c> with its Access requirement
    /// (<c>audit.events.read</c> on <c>course/{courseId}</c>). Needs <see cref="AddCourseAuditView"/>.
    /// </summary>
    public static IEndpointRouteBuilder MapCourseAuditEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var registered = endpoints.ServiceProvider.GetService<IServiceProviderIsService>();
        if (registered is null || !registered.IsService(typeof(CourseAuditReadAuthorizer)))
        {
            // #336 allows this one: a wrong composition stops the start, so the endpoint is never unprotected.
            throw new InvalidOperationException(
                "Call AddCourseAuditView() before MapCourseAuditEndpoints(); the course audit endpoint is not mapped without its authorization.");
        }

        endpoints.MapGet(CourseAuditEndpointRoute.Pattern, CourseAuditEndpointHandler.HandleAsync)
            .RequireCourseAuditRead()
            .WithName("GetCourseAuditEvents");

        return endpoints;
    }
}
