using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NUnit.Framework;
using Platform.Access.Composition;
using Platform.Audit.Application.CourseView;
using Platform.Audit.Composition;

namespace Platform.Audit.Tests.CourseView;

/// <summary>SEC-04: the per-account limiter of the course audit endpoint, without a host.</summary>
[TestFixture]
public sealed class CourseAuditRateLimiterTests
{
    private static readonly Guid AccountA = Guid.Parse("a0000000-0000-4000-8000-00000000000a");
    private static readonly Guid AccountB = Guid.Parse("b0000000-0000-4000-8000-00000000000b");

    private static CourseAuditRateLimiter Limiter(int permits, int windowSeconds = 3600) =>
        new(Options.Create(new CourseAuditRateLimitOptions { PermitLimit = permits, WindowSeconds = windowSeconds }));

    [Test]
    public void PermitsUpToTheLimit_ThenRefusesWithRetryAfter()
    {
        using var limiter = Limiter(3);

        var decisions = Enumerable.Range(0, 4).Select(_ => limiter.TryAcquire(AccountA)).ToArray();

        Assert.Multiple(() =>
        {
            Assert.That(decisions.Take(3).Select(d => d.Allowed), Is.All.True);
            Assert.That(decisions[3].Allowed, Is.False);
            Assert.That(decisions[3].RetryAfterSeconds, Is.InRange(1, 3600));
        });
    }

    [Test]
    public void AccountsHaveSeparateBudgets()
    {
        using var limiter = Limiter(1);

        var a1 = limiter.TryAcquire(AccountA);
        var a2 = limiter.TryAcquire(AccountA);
        var b1 = limiter.TryAcquire(AccountB);

        Assert.Multiple(() =>
        {
            Assert.That(a1.Allowed, Is.True);
            Assert.That(a2.Allowed, Is.False);
            Assert.That(b1.Allowed, Is.True);
        });
    }

    [Test]
    public void ParallelRequests_NeverGetMoreThanTheLimit()
    {
        using var limiter = Limiter(10);

        var allowed = 0;
        Parallel.For(0, 200, _ =>
        {
            if (limiter.TryAcquire(AccountA).Allowed)
                Interlocked.Increment(ref allowed);
        });

        Assert.That(allowed, Is.EqualTo(10));
    }

    [TestCase(0, 60)]
    [TestCase(CourseAuditRateLimitOptions.MaxPermitLimit + 1, 60)]
    [TestCase(30, 0)]
    [TestCase(30, CourseAuditRateLimitOptions.MaxWindowSeconds + 1)]
    public void OutOfRangeSettings_AreRefused(int permits, int windowSeconds)
    {
        Assert.Throws<OptionsValidationException>(() => Limiter(permits, windowSeconds).Dispose());
    }

    [Test]
    public void Composition_RegistersOneLimiter_WithTheDefaults()
    {
        using var provider = Composition().BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });

        var options = provider.GetRequiredService<IOptions<CourseAuditRateLimitOptions>>().Value;

        Assert.Multiple(() =>
        {
            Assert.That(provider.GetRequiredService<CourseAuditRateLimiter>(),
                Is.SameAs(provider.GetRequiredService<CourseAuditRateLimiter>()));
            Assert.That(options.PermitLimit, Is.EqualTo(30));
            Assert.That(options.WindowSeconds, Is.EqualTo(60));
        });
    }

    [Test]
    public void Composition_ReadsTheConfigurationSection()
    {
        var services = Composition();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"{CourseAuditRateLimitOptions.Section}:PermitLimit"] = "5",
            [$"{CourseAuditRateLimitOptions.Section}:WindowSeconds"] = "120"
        }).Build());
        using var provider = services.BuildServiceProvider();

        var options = provider.GetRequiredService<IOptions<CourseAuditRateLimitOptions>>().Value;

        Assert.Multiple(() =>
        {
            Assert.That(options.PermitLimit, Is.EqualTo(5));
            Assert.That(options.WindowSeconds, Is.EqualTo(120));
        });
    }

    [Test]
    public void Composition_RefusesAnInvalidConfiguredLimit()
    {
        var services = Composition();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"{CourseAuditRateLimitOptions.Section}:PermitLimit"] = "0"
        }).Build());
        using var provider = services.BuildServiceProvider();

        Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<CourseAuditRateLimiter>());
    }

    private static ServiceCollection Composition()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAudit();
        services.AddAccessControl();
        services.AddAuditPersistence("Host=127.0.0.1;Port=1;Database=unused;Username=unused");
        services.AddCourseAuditView();
        return services;
    }
}
