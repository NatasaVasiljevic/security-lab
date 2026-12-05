using System.Threading.RateLimiting;
using Microsoft.Extensions.Options;

namespace Platform.Api.Modules.Identity.RateLimiting;

/// <summary>
/// Limits password change attempts per authenticated account,
/// independently of the client's IP address.
/// </summary>
public sealed class PasswordChangeAccountRateLimiter
    : IDisposable
{
    private readonly PartitionedRateLimiter<Guid> _limiter;

    public PasswordChangeAccountRateLimiter(
        IOptions<IdentityRateLimitOptions> options)
    {
        WindowLimit limit =
            options.Value.PasswordChangePerAccount;

        _limiter =
            PartitionedRateLimiter.Create<Guid, Guid>(
                accountId =>
                    RateLimitPartition.GetSlidingWindowLimiter(
                        accountId,
                        _ => new SlidingWindowRateLimiterOptions
                        {
                            PermitLimit = limit.PermitLimit,
                            Window = TimeSpan.FromSeconds(
                                limit.WindowSeconds),
                            SegmentsPerWindow = 6,
                            QueueLimit = 0,
                            AutoReplenishment = true
                        }));
    }

    public RateLimitLease Acquire(Guid accountId)
    {
        return _limiter.AttemptAcquire(accountId, 1);
    }

    public void Dispose()
    {
        _limiter.Dispose();
    }
}