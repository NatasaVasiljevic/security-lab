using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Platform.Audit.Application.CourseView;

namespace Platform.Audit.Composition;

public static class CourseAuditRateLimitServiceCollectionExtensions
{
    /// <summary>
    /// SEC-04 (AUD-06, S-14): per-account request limit for <c>GET /api/courses/{courseId}/audit-events</c>.
    /// One limiter for the process (singleton, no request state). The configuration section
    /// <c>Audit:CourseView:RateLimit</c> is optional; a wrong value stops the start (ValidateOnStart).
    /// It registers no query, writer or endpoint: the route is <c>MapCourseAuditEvents()</c> over S-15.
    /// </summary>
    public static IServiceCollection AddCourseAuditRateLimit(this IServiceCollection services)
    {
        services.AddOptions<CourseAuditRateLimitOptions>()
            .Configure<IServiceProvider>((options, provider) =>
                provider.GetService<IConfiguration>()?.GetSection(CourseAuditRateLimitOptions.Section).Bind(options))
            .Validate(options => options.IsValid,
                $"{CourseAuditRateLimitOptions.Section}: PermitLimit must be 1..{CourseAuditRateLimitOptions.MaxPermitLimit} and WindowSeconds 1..{CourseAuditRateLimitOptions.MaxWindowSeconds}.")
            .ValidateOnStart();
        services.TryAddSingleton<CourseAuditRateLimiter>();
        return services;
    }
}
