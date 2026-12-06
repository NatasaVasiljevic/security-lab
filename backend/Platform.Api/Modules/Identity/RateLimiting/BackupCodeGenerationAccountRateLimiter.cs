using System.Threading.RateLimiting;
using Microsoft.Extensions.Options;

namespace Platform.Api.Modules.Identity.RateLimiting;

public sealed class BackupCodeGenerationAccountRateLimiter
    : IDisposable
{
    private readonly PartitionedRateLimiter<Guid> _limiter;

    public BackupCodeGenerationAccountRateLimiter(
        IOptions<IdentityRateLimitOptions> options)
    {
        WindowLimit limit =
            options.Value.BackupCodeGeneratePerAccount;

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