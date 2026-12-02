using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Platform.Access.Composition;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Api.Modules.Identity.RateLimiting;
using Platform.SessionSecurity.Contracts;

// IDN-22 TIM 09
namespace Platform.Api.Modules.SessionSecurity.LoginHistory;

/// <summary>
/// IDN-22: login history over the real audit trail (<see cref="AuditLoginHistorySource"/>, scoped like the
/// audit reader), the Access action with its policy (before <c>AddAccessControl()</c>, guaranteed by the
/// position of <c>AddSessionSecurity()</c>) and the rate limit policy (SEC-04). The IDN-05 limiter options are
/// extended, not replaced, so IDN-05 files are not changed.
/// </summary>
public static class SessionSecurityLoginHistoryRegistration
{
    public static IServiceCollection AddSessionSecurityLoginHistory(this IServiceCollection services)
    {
        services.AddScoped<ILoginHistorySource, AuditLoginHistorySource>();
        services.AddAccessAction<LoginHistoryReadPolicy>(
            new ActionDefinition(LoginHistoryAccessActions.Read, ActionScope.Authenticated, null, false));
        services.Configure<RateLimiterOptions>(options => options.AddPolicy(
            LoginHistoryRateLimit.PolicyName,
            http => RateLimitPartition.GetFixedWindowLimiter(
                IdentityRateLimitingExtensions.ClientPartitionKey(http.Connection.RemoteIpAddress),
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = LoginHistoryRateLimit.PermitLimit,
                    Window = LoginHistoryRateLimit.Window,
                    QueueLimit = LoginHistoryRateLimit.QueueLimit,
                    AutoReplenishment = true,
                })));
        return services;
    }
}
