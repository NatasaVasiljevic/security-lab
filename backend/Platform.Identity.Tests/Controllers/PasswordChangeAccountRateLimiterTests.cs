using System.Threading.RateLimiting;
using Microsoft.Extensions.Options;
using Platform.Api.Modules.Identity.RateLimiting;

namespace Platform.Identity.Tests.Controllers;

[TestFixture]
[Category("IDN-04")]
public sealed class PasswordChangeAccountRateLimiterTests
{
    private const int PermitLimit = 3;
    private const int WindowSeconds = 900;

    [Test]
    public void Acquire_WithinLimit_ShouldAllowRequests()
    {
        // Arrange
        using PasswordChangeAccountRateLimiter limiter =
            CreateLimiter();

        Guid accountId = Guid.NewGuid();

        // Act & Assert
        for (int index = 0; index < PermitLimit; index++)
        {
            using RateLimitLease lease =
                limiter.Acquire(accountId);

            Assert.That(lease.IsAcquired, Is.True);
        }
    }

    [Test]
    public void Acquire_ExhaustedLimit_ShouldRejectRequest()
    {
        // Arrange
        using PasswordChangeAccountRateLimiter limiter =
            CreateLimiter();

        Guid accountId = Guid.NewGuid();

        ExhaustLimit(limiter, accountId);

        // Act
        using RateLimitLease rejected =
            limiter.Acquire(accountId);

        // Assert
        Assert.That(rejected.IsAcquired, Is.False);
    }

    [Test]
    public void Acquire_OtherAccount_ShouldRemainIndependent()
    {
        // Arrange
        using PasswordChangeAccountRateLimiter limiter =
            CreateLimiter();

        Guid firstAccount = Guid.NewGuid();
        Guid secondAccount = Guid.NewGuid();

        ExhaustLimit(limiter, firstAccount);

        // Act
        using RateLimitLease first =
            limiter.Acquire(firstAccount);

        using RateLimitLease second =
            limiter.Acquire(secondAccount);

        // Assert
        Assert.That(first.IsAcquired, Is.False);
        Assert.That(second.IsAcquired, Is.True);
    }

    [Test]
    public async Task Acquire_ConcurrentRequests_ShouldRespectLimit()
    {
        // Arrange
        using PasswordChangeAccountRateLimiter limiter =
            CreateLimiter();

        Guid accountId = Guid.NewGuid();

        const int requestCount = 30;

        Task<bool>[] requests =
            Enumerable.Range(0, requestCount)
                .Select(_ => Task.Run(() =>
                {
                    using RateLimitLease lease =
                        limiter.Acquire(accountId);

                    return lease.IsAcquired;
                }))
                .ToArray();

        // Act
        bool[] results = await Task.WhenAll(requests);

        // Assert
        Assert.That(
            results.Count(acquired => acquired),
            Is.EqualTo(PermitLimit));

        Assert.That(
            results.Count(acquired => !acquired),
            Is.EqualTo(requestCount - PermitLimit));
    }

    private static void ExhaustLimit(
        PasswordChangeAccountRateLimiter limiter,
        Guid accountId)
    {
        for (int index = 0; index < PermitLimit; index++)
        {
            using RateLimitLease lease =
                limiter.Acquire(accountId);

            Assert.That(lease.IsAcquired, Is.True);
        }
    }

    private static PasswordChangeAccountRateLimiter CreateLimiter()
    {
        IdentityRateLimitOptions options = new()
        {
            PasswordChangePerAccount = new WindowLimit
            {
                PermitLimit = PermitLimit,
                WindowSeconds = WindowSeconds
            }
        };

        return new PasswordChangeAccountRateLimiter(
            new OptionsWrapper<IdentityRateLimitOptions>(
                options));
    }
}