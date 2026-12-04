using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Platform.Api.Modules.Membership;
using Platform.Identity.Development;
using Platform.Identity.Enums;
using Platform.Identity.Persistence;
using Platform.Membership.Tests.Testing;

namespace Platform.Membership.Tests.Composition;

/// <summary>
/// ACC-07, privremeno dok ACC-03 nema vlasnika: probni nastavnik i saradnik za lokalnu demonstraciju
/// delegacija. Seed postoji samo u Development-u, isključen je dok se eksplicitno ne uključi, koristi
/// prave probne naloge i ne ruši start API-ja kada baza ne radi ili connection string nije podešen.
/// </summary>
[TestFixture]
public sealed class DelegationDevelopmentDemoSeedTests
{
    [TestCase(null)]
    [TestCase("")]
    [TestCase("false")]
    [TestCase("yes")]
    [TestCase("1")]
    public async Task Seed_is_off_unless_explicitly_enabled(string? value)
    {
        var scopes = new RecordingScopes();
        var seed = Seed(scopes, value, new RecordingLogger<DelegationDevelopmentDemoSeed>());

        await seed.StartAsync(CancellationToken.None);

        Assert.That(scopes.Created, Is.Zero);
    }

    [TestCase("Development", true)]
    [TestCase("Production", false)]
    public void Seed_is_registered_only_in_development(string environmentName, bool registered)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());

        services.AddMembership(new TestHostEnvironment(environmentName));

        Assert.That(
            services.Any(descriptor => descriptor.ServiceType == typeof(IHostedService)
                && descriptor.ImplementationType == typeof(DelegationDevelopmentDemoSeed)),
            Is.EqualTo(registered));
    }

    [Test]
    public void Demo_accounts_are_active_development_accounts()
    {
        var teacher = DevelopmentAccountSeeder.All.Single(account => account.Id == DelegationDevelopmentDemoSeed.Teacher);
        var assistant = DevelopmentAccountSeeder.All.Single(account => account.Id == DelegationDevelopmentDemoSeed.Assistant);

        Assert.That(teacher.Role, Is.EqualTo(AccountRole.Teacher));
        Assert.That(teacher.Status, Is.EqualTo(AccountStatus.Active));
        Assert.That(assistant.Status, Is.EqualTo(AccountStatus.Active));
        Assert.That(assistant.Id, Is.Not.EqualTo(teacher.Id));
    }

    [Test]
    public void Cancellation_is_passed_on_before_any_database_access()
    {
        var scopes = new RecordingScopes();
        var seed = Seed(scopes, "true", new RecordingLogger<DelegationDevelopmentDemoSeed>());
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        Assert.CatchAsync<OperationCanceledException>(() => seed.StartAsync(cancelled.Token));
        Assert.That(scopes.Created, Is.Zero);
    }

    [Test]
    public async Task Unavailable_database_is_logged_and_startup_continues()
    {
        // Npgsql daje pravu grešku (port 1 odbija vezu). Seed staje posle prve provere, pre kurseva i upisa:
        // CoursesDbContext i IMembershipStore nisu registrovani, pa bi dalji korak pao drugom greškom.
        var services = new ServiceCollection();
        services.AddScoped(_ => new PlatformIdentityDbContext(
            new DbContextOptionsBuilder<PlatformIdentityDbContext>()
                .UseNpgsql(UnreachableMembershipDatabase.ConnectionString)
                .Options));
        await using var provider = services.BuildServiceProvider();
        var logger = new RecordingLogger<DelegationDevelopmentDemoSeed>();
        var seed = Seed(provider.GetRequiredService<IServiceScopeFactory>(), "true", logger);

        // Bez izuzetka: greška baze se beleži, a API nastavlja start.
        await seed.StartAsync(CancellationToken.None);

        Assert.That(logger.Entries, Has.Count.EqualTo(1));
        Assert.That(logger.Entries[0].Level, Is.EqualTo(LogLevel.Warning));
        Assert.That(logger.Entries[0].Message, Does.Contain("unavailable"));
    }

    [Test]
    public async Task Missing_connection_string_is_logged_without_database_access()
    {
        // Kao kad ConnectionStrings:Identity nije podešen: EF bi bacio InvalidOperationException, koji seed ne hvata.
        var services = new ServiceCollection();
        services.AddScoped(_ => new PlatformIdentityDbContext(
            new DbContextOptionsBuilder<PlatformIdentityDbContext>()
                .UseNpgsql((string?)null)
                .Options));
        await using var provider = services.BuildServiceProvider();
        var logger = new RecordingLogger<DelegationDevelopmentDemoSeed>();
        var seed = Seed(provider.GetRequiredService<IServiceScopeFactory>(), "true", logger);

        await seed.StartAsync(CancellationToken.None);

        Assert.That(logger.Entries, Has.Count.EqualTo(1));
        Assert.That(logger.Entries[0].Level, Is.EqualTo(LogLevel.Warning));
        Assert.That(logger.Entries[0].Message, Does.Contain("ConnectionStrings:Identity"));
    }

    private static DelegationDevelopmentDemoSeed Seed(
        IServiceScopeFactory scopes,
        string? enabled,
        RecordingLogger<DelegationDevelopmentDemoSeed> logger) =>
        new(
            scopes,
            new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    [DelegationDevelopmentDemoSeed.EnabledKey] = enabled
                })
                .Build(),
            TimeProvider.System,
            logger);

    private sealed class RecordingScopes : IServiceScopeFactory
    {
        public int Created { get; private set; }

        public IServiceScope CreateScope()
        {
            Created++;
            return new ServiceCollection().BuildServiceProvider().CreateScope();
        }
    }
}
