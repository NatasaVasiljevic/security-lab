// IDN-22 TIM 09
namespace Platform.Api.Modules.SessionSecurity.LoginHistory;

/// <summary>
/// IDN-22 / SEC-04: limit of the personal login history endpoint, per client address (same partition key as
/// IDN-05). The 429 response and its headers are set by the IDN-05 limiter configuration.
/// The limiter runs after SessionCheckMiddleware and the Access check (UseIdentityRateLimiting comes after
/// UseAccessControl in Program.cs), so only requests with a valid session count; a request without one gets 401
/// from Access and never reaches the quota. Known limit: the key is the client address, the partition shared with
/// IDN-05, so users behind one NAT, or behind a proxy that is not configured as a known proxy, share one quota of
/// 30 requests per minute. Another address always has its own quota.
/// </summary>
public static class LoginHistoryRateLimit
{
    public const string PolicyName = "session-security-login-history";

    public const int PermitLimit = 30;

    public const int QueueLimit = 0;

    public static readonly TimeSpan Window = TimeSpan.FromMinutes(1);
}
