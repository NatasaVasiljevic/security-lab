using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Platform.Membership.Composition;
using Platform.Membership.Contracts;
using Platform.Membership.Infrastructure.Courses;
using Platform.Membership.Infrastructure.Persistence;
using Platform.Membership.Tests.Testing;
using Platform.Access.Contracts;
using Platform.Membership.Infrastructure.AccessControl;

namespace Platform.Membership.Tests.Composition;

// ACC-02-1: modul se uključuje jednim pozivom i bira privremene delove prema okruženju.
[TestFixture]
public sealed class MembershipCompositionTests
{
    [Test]
    public async Task Development_uses_development_courses()
    {
        await using var provider = BuildProvider("Development");
        var courses = provider.GetRequiredService<ICourseReader>();

        var active = await courses.FindAsync(DevelopmentCourses.SecurityLab);
        var archived = await courses.FindAsync(DevelopmentCourses.ArchivedCourse);

        Assert.That(courses, Is.InstanceOf<DevelopmentCourseReader>());
        Assert.That(active.Status, Is.EqualTo(ReadStatus.Found));
        Assert.That(active.Value!.IsArchived, Is.False);
        Assert.That(archived.Value!.IsArchived, Is.True);
    }

    [Test]
    public async Task Outside_development_no_course_is_known_fail_closed()
    {
        await using var provider = BuildProvider("Production");
        var courses = provider.GetRequiredService<ICourseReader>();

        var course = await courses.FindAsync(DevelopmentCourses.SecurityLab);

        Assert.That(courses, Is.InstanceOf<UnavailableCourseReader>());
        Assert.That(course.Status, Is.EqualTo(ReadStatus.NotFound));
    }

    [Test]
    public void Outside_development_access_checks_use_the_membership_database()
    {
        var services = Register("Production");

        var reader = services.Single(d => d.ServiceType == typeof(IMembershipReader));

        Assert.That(reader.ImplementationType, Is.EqualTo(typeof(StoreMembershipReader)));
    }

    [Test]
    public void Development_leaves_the_local_demo_membership_reader_in_place()
    {
        var services = Register("Development");

        Assert.That(services.Any(d => d.ServiceType == typeof(IMembershipReader)), Is.False);
    }

    // #323: bez okruženja modul se ne odbija izuzetkom, nego se registruje kao u produkciji (fail-closed).
    [Test]
    public void Without_an_environment_the_module_is_registered_as_in_production()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());

        Assert.DoesNotThrow(() => services.AddMembershipModule(environment: null!));

        Assert.That(
            services.Single(d => d.ServiceType == typeof(ICourseReader)).ImplementationType,
            Is.EqualTo(typeof(UnavailableCourseReader)));
        Assert.That(
            services.Single(d => d.ServiceType == typeof(IMembershipReader)).ImplementationType,
            Is.EqualTo(typeof(StoreMembershipReader)));
    }


    [TestCase(true)]
    [TestCase(false)]
    public async Task DevelopmentSeed_HandlesOperationalFailureDuringMigrationOrReadinessCheck(bool migrate)
    {
        var factory = new FailingContextFactory(new TimeoutException("Test database timeout."));
        await using var provider = SeedServices("Development", migrate, seed: !migrate, factory);

        await provider.SeedMembershipDevelopmentDataAsync();

        Assert.That(factory.Calls, Is.EqualTo(1));
    }

    [Test]
    public void DevelopmentSeed_DoesNotHideMissingDatabaseFactory()
    {
        using var provider = SeedServices("Development", migrate: true, seed: true);

        var failure = Assert.ThrowsAsync<InvalidOperationException>(() => provider.SeedMembershipDevelopmentDataAsync());
        Assert.That(failure!.Message, Does.Contain(nameof(IDbContextFactory<MembershipDbContext>)));
    }

    [Test]
    public void DevelopmentSeed_DoesNotHideUnexpectedDefectDuringMigration()
    {
        var defect = new InvalidOperationException("Test context factory defect.");
        using var provider = SeedServices("Development", migrate: true, seed: true,
            new FailingContextFactory(defect));

        var failure = Assert.ThrowsAsync<InvalidOperationException>(() => provider.SeedMembershipDevelopmentDataAsync());
        Assert.That(failure, Is.SameAs(defect));
    }

    [TestCase("Production")]
    [TestCase("Development")]
    public async Task DevelopmentSeed_SkipsDatabaseWhenDisabledOrOutsideDevelopment(string environment)
    {
        var factory = new FailingContextFactory(new InvalidOperationException("Database should not be used."));
        var enable = environment == "Production";
        await using var provider = SeedServices(environment, migrate: enable, seed: enable, factory);

        await provider.SeedMembershipDevelopmentDataAsync();

        Assert.That(factory.Calls, Is.Zero);
    }

    [Test]
    public void DevelopmentSeed_PropagatesCallerCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var factory = new FailingContextFactory(new OperationCanceledException(cancellation.Token));
        using var provider = SeedServices("Development", migrate: true, seed: true, factory);

        var failure = Assert.CatchAsync<OperationCanceledException>(() =>
            provider.SeedMembershipDevelopmentDataAsync(cancellation.Token));
        Assert.That(failure!.CancellationToken, Is.EqualTo(cancellation.Token));
    }

    private static ServiceProvider SeedServices(string environment, bool migrate, bool seed,
        FailingContextFactory? factory = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IHostEnvironment>(new TestHostEnvironment(environment));
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["ConnectionStrings:Membership"] = "Host=127.0.0.1;Database=membership_seed_fixture",
                ["Membership:Development:MigrateOnStartup"] = migrate.ToString(),
                ["Membership:Development:SeedOnStartup"] = seed.ToString(),
            }).Build());
        if (factory is not null)
            services.AddSingleton<IDbContextFactory<MembershipDbContext>>(factory);
        return services.BuildServiceProvider();
    }

    private sealed class FailingContextFactory(Exception failure) : IDbContextFactory<MembershipDbContext>
    {
        public int Calls { get; private set; }

        public MembershipDbContext CreateDbContext() => throw failure;

        public Task<MembershipDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromException<MembershipDbContext>(failure);
        }
    }

    private static ServiceCollection Register(string environmentName)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddMembershipModule(new TestHostEnvironment(environmentName));
        return services;
    }

    private static ServiceProvider BuildProvider(string environmentName)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddMembershipModule(new TestHostEnvironment(environmentName));
        return services.BuildServiceProvider();
    }
}