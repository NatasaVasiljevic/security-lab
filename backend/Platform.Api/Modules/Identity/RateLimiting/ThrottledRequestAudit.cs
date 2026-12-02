using Platform.Audit.Contracts;
using Platform.Identity.Services.Audit;

namespace Platform.Api.Modules.Identity.RateLimiting;

/// <summary>
/// The audit event written when the IP limiter refuses a request of one policy. <see cref="Kind"/> only names
/// the event in operational log lines and is always lower case, so the lines are easy to search; the event itself carries server correlation and nothing from the request.
/// </summary>
internal sealed record ThrottledRequestAudit(
    string Kind,
    Func<IdentityAuditProducer, string, CancellationToken, ValueTask<AuditWriteResult>> Write)
{
    /// <summary>AUD-01: <c>auth.login.throttled</c>.</summary>
    public static ThrottledRequestAudit Login { get; } =
        new("login", static (producer, correlationId, ct) => producer.LoginThrottledAsync(correlationId, ct));

    /// <summary>#270: <c>auth.mfa.throttled</c>, never <c>auth.login.throttled</c> for an MFA route.</summary>
    public static ThrottledRequestAudit Mfa { get; } =
        new("mfa", static (producer, correlationId, ct) => producer.MfaThrottledAsync(correlationId, ct));
}
