using System.Threading.RateLimiting;
using Microsoft.Extensions.Options;

namespace Platform.Audit.Application.CourseView;

/// <summary>
/// SEC-04 for the course audit endpoint: how many views one account may request per window.
/// Bound from <c>Audit:CourseView:RateLimit</c> when the host has configuration.
/// The defaults are provisional (D5) and not yet measured under a load profile (OPS-06).
/// </summary>
public sealed class CourseAuditRateLimitOptions
{
    public const string Section = "Audit:CourseView:RateLimit";
    public const int MaxPermitLimit = 1000;
    public const int MaxWindowSeconds = 3600;

    public int PermitLimit { get; set; } = 30;

    public int WindowSeconds { get; set; } = 60;

    internal bool IsValid =>
        PermitLimit is >= 1 and <= MaxPermitLimit && WindowSeconds is >= 1 and <= MaxWindowSeconds;
}

/// <summary>Result of <see cref="CourseAuditRateLimiter.TryAcquire"/>.</summary>
public readonly record struct CourseAuditRateDecision(bool Allowed, int RetryAfterSeconds)
{
    public static CourseAuditRateDecision Permit { get; } = new(true, 0);
}

/// <summary>
/// Fixed window per account, held in memory by this process (singleton).
/// <list type="bullet">
/// <item>The route calls it only after the Access middleware allowed <c>audit.events.read</c> on the
/// route course. A refused caller therefore gets the same 401/403 whatever the limit state is, and an
/// outsider cannot use up a teacher's budget.</item>
/// <item>The key is the account alone, not the course, so asking for many courses does not multiply
/// the budget.</item>
/// <item>Requests with refused filters count too; a limited request reaches neither S-15 nor storage.</item>
/// </list>
/// The process-wide ASP.NET limiter (IDN-05) is not used, because it runs before the subject is
/// known and its partitions are per IP address. A teaching lab often shares one address.
/// </summary>
public sealed class CourseAuditRateLimiter : IDisposable
{
    private readonly PartitionedRateLimiter<Guid> limiter;
    private readonly int windowSeconds;

    public CourseAuditRateLimiter(IOptions<CourseAuditRateLimitOptions> options)
    {
        var value = options.Value;
        if (!value.IsValid)
        {
            // #336 allows this one: a wrong configuration stops the start. ValidateOnStart reports it first.
            throw new OptionsValidationException(
                nameof(CourseAuditRateLimitOptions), typeof(CourseAuditRateLimitOptions),
                [$"{CourseAuditRateLimitOptions.Section}: PermitLimit must be 1..{CourseAuditRateLimitOptions.MaxPermitLimit} and WindowSeconds 1..{CourseAuditRateLimitOptions.MaxWindowSeconds}."]);
        }

        windowSeconds = value.WindowSeconds;
        var permits = value.PermitLimit;
        var window = TimeSpan.FromSeconds(value.WindowSeconds);
        limiter = PartitionedRateLimiter.Create<Guid, Guid>(account => RateLimitPartition.GetFixedWindowLimiter(
            account,
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = permits,
                Window = window,
                QueueLimit = 0,
                AutoReplenishment = true
            }));
    }

    public CourseAuditRateDecision TryAcquire(Guid accountId)
    {
        using var lease = limiter.AttemptAcquire(accountId);
        if (lease.IsAcquired)
            return CourseAuditRateDecision.Permit;

        var retryAfter = lease.TryGetMetadata(MetadataName.RetryAfter, out var wait)
            ? (int)Math.Ceiling(wait.TotalSeconds)
            : windowSeconds;
        return new CourseAuditRateDecision(false, Math.Max(1, retryAfter));
    }

    public void Dispose() => limiter.Dispose();
}
