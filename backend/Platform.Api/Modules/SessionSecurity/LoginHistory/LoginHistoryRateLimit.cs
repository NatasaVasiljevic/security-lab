// IDN-22 TIM 09
namespace Platform.Api.Modules.SessionSecurity.LoginHistory;

/// <summary>
/// IDN-22 / SEC-04: limit of the personal login history endpoint, per client address (same partition key as
/// IDN-05). The 429 response and its headers are set by the IDN-05 limiter configuration.
/// Known limit: users behind one NAT, or behind a proxy that is not configured as a known proxy, share one
/// address and therefore one quota of 30 requests per minute. The key is not the account, because the limiter runs
/// before the session is read for this route (SessionCheckMiddleware runs after it), so the account is not known
/// there without a second session lookup per request. Another address always has its own quota.
/// </summary>
public static class LoginHistoryRateLimit
{
    public const string PolicyName = "session-security-login-history";

    public const int PermitLimit = 30;

    public const int QueueLimit = 0;

    public static readonly TimeSpan Window = TimeSpan.FromMinutes(1);
}
