using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Platform.Api.Development;
using Platform.Api.Modules.Laboratories.Infrastructure;
using Platform.Api.Modules.RevisionReviews;
using Platform.Api.Security.RevisionAuthorization;
using Platform.Identity.Development;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Credentials;
using Platform.Identity.Persistence;
using Platform.Identity.Services.Credentials;
using Platform.Laboratories.Domain.Enums;
using Platform.Laboratories.Infrastructure.Composition;
using Platform.Laboratories.Infrastructure.Persistence;
using Testcontainers.PostgreSql;

namespace Platform.Laboratories.IntegrationTests;

/// <summary>REV-05 local demo: migrations from an empty database, then a seed that a restart does not duplicate.</summary>
[TestFixture]
[Category("Integration")]
[NonParallelizable]
public sealed class RevisionReviewDemoSeedTests
{
    private readonly PostgreSqlContainer database = Database("rev05_demo_seed");
    private readonly string password = "Rev05-" + Guid.NewGuid().ToString("N");

    [OneTimeSetUp]
    public Task StartDatabase() => database.StartAsync();

    [OneTimeTearDown]
    public async Task StopDatabase() => await database.DisposeAsync();

    [Test]
    public async Task EmptyDatabase_MigratesAndSeedsEveryDemoCase_AndRestartAddsNothing()
    {
        using var host = Host(database.GetConnectionString(), enabled: true);
        await PrepareIdentityAsync(host);

        Assert.That(await host.Services.ApplyRevisionMigrationsAsync(), Is.True);
        await host.Services.SeedCoursePublishPoliciesAsync();
        await host.Services.SeedRevisionReviewDemoAsync();
        var first = await Snapshot(database.GetConnectionString());

        Assert.That(await host.Services.ApplyRevisionMigrationsAsync(), Is.True);
        await host.Services.SeedCoursePublishPoliciesAsync();
        await host.Services.SeedRevisionReviewDemoAsync();
        var second = await Snapshot(database.GetConnectionString());

        await using var db = Laboratories(database.GetConnectionString());
        var statuses = await db.LabRevisions.AsNoTracking()
            .ToDictionaryAsync(revision => revision.Id, revision => revision.Status);
        var published = await db.ReviewOperations.AsNoTracking()
            .Where(operation => operation.RevisionId == RevisionReviewDemoSeed.PublishedWithHistory)
            .OrderBy(operation => operation.Version).ToListAsync();
        Assert.Multiple(() =>
        {
            Assert.That(statuses, Is.EquivalentTo(new Dictionary<Guid, LabRevisionStatus>
            {
                [RevisionReviewDemoSeed.InReviewByOtherTeacher] = LabRevisionStatus.InReview,
                [RevisionReviewDemoSeed.InReviewOwn] = LabRevisionStatus.InReview,
                [RevisionReviewDemoSeed.DraftOwn] = LabRevisionStatus.Draft,
                [RevisionReviewDemoSeed.PublishedWithHistory] = LabRevisionStatus.Published
            }));
            Assert.That(published.Select(operation => operation.Action),
                Is.EqualTo(new[] { "submit", "return", "submit", "approve" }));
            Assert.That(published[1].Comment, Is.Not.Empty);
            Assert.That(published[3].Number, Is.EqualTo(1));
            Assert.That(published[3].LaboratoryId, Is.EqualTo(LaboratoryDemoSeed.LaboratoryId));
            Assert.That(published[3].Snapshot, Is.Not.Null);
            Assert.That(System.Text.Json.JsonSerializer.Deserialize<PublicationDefinition>(published[3].Snapshot!,
                System.Text.Json.JsonSerializerOptions.Web)?.Validate(), Is.Empty);
            Assert.That(first, Is.EqualTo((14, 4, 6, 2)));
            Assert.That(second, Is.EqualTo(first));
        });
    }

    [Test]
    public async Task SecondTeacherEmailWithOtherId_LeavesAccountAndSkipsGrantsAndRevisions()
    {
        await using var other = Database("rev05_demo_other_id");
        await other.StartAsync();
        using var host = Host(other.GetConnectionString(), enabled: true);
        await PrepareIdentityAsync(host);
        var otherId = Guid.NewGuid();
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var identity = scope.ServiceProvider.GetRequiredService<PlatformIdentityDbContext>();
            var account = new UserAccount(otherId, RevisionReviewDemoSeed.SecondTeacherEmail,
                AccountStatus.Active, AccountRole.Teacher);
            account.SetPasswordHash("unchanged-hash");
            identity.Accounts.Add(account);
            await identity.SaveChangesAsync();
        }

        Assert.That(await host.Services.ApplyRevisionMigrationsAsync(), Is.True);
        await host.Services.SeedCoursePublishPoliciesAsync();
        await host.Services.SeedRevisionReviewDemoAsync();

        await using var check = host.Services.CreateAsyncScope();
        var stored = await check.ServiceProvider.GetRequiredService<PlatformIdentityDbContext>().Accounts.AsNoTracking()
            .Where(value => value.Email == RevisionReviewDemoSeed.SecondTeacherEmail).ToListAsync();
        var seeded = await Snapshot(other.GetConnectionString());
        Assert.Multiple(() =>
        {
            Assert.That(stored.Select(value => (value.Id, value.PasswordHash)),
                Is.EqualTo(new[] { (otherId, (string?)"unchanged-hash") }));
            Assert.That(seeded, Is.EqualTo((0, 0, 0, 0)));
        });
    }

    [Test]
    public async Task SecondTeacherNotPrepared_SkipsGrantsAndRevisions()
    {
        await using var other = Database("rev05_demo_no_teacher");
        await other.StartAsync();
        using var host = Host(other.GetConnectionString(), enabled: true, developmentPassword: null);
        await using (var scope = host.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<PlatformIdentityDbContext>().Database.MigrateAsync();

        Assert.That(await host.Services.ApplyRevisionMigrationsAsync(), Is.True);
        await host.Services.SeedCoursePublishPoliciesAsync();
        await host.Services.SeedRevisionReviewDemoAsync();

        await using var check = host.Services.CreateAsyncScope();
        var created = await check.ServiceProvider.GetRequiredService<PlatformIdentityDbContext>().Accounts
            .AnyAsync(value => value.Email == RevisionReviewDemoSeed.SecondTeacherEmail);
        var seeded = await Snapshot(other.GetConnectionString());
        Assert.Multiple(() =>
        {
            Assert.That(created, Is.False);
            Assert.That(seeded, Is.EqualTo((0, 0, 0, 0)));
        });
    }

    [Test]
    public async Task WithoutLabDemo_DoesNotMigrateOrSeed()
    {
        await using var empty = Database("rev05_demo_off");
        await empty.StartAsync();
        using var host = Host(empty.GetConnectionString(), enabled: false);

        Assert.That(await host.Services.ApplyRevisionMigrationsAsync(), Is.False);
        await host.Services.SeedRevisionReviewDemoAsync();

        await using var db = new LaboratoriesDbContext(new DbContextOptionsBuilder<LaboratoriesDbContext>()
            .UseNpgsql(empty.GetConnectionString()).Options);
        Assert.That(await db.Database.GetAppliedMigrationsAsync(), Is.Empty);
    }

    [Test]
    public async Task UnavailableDatabase_ReturnsFalseAndSeedDoesNotFail()
    {
        using var host = Host("Host=127.0.0.1;Port=1;Database=none;Username=none;Password=none;Timeout=2", enabled: true);

        Assert.That(await host.Services.ApplyRevisionMigrationsAsync(), Is.False);
        await host.Services.SeedRevisionReviewDemoAsync();
    }

    private static PostgreSqlContainer Database(string name) => new PostgreSqlBuilder("postgres:17-alpine")
        .WithDatabase(name).WithUsername(name).WithPassword(Guid.NewGuid().ToString("N")).Build();

    private IHost Host(string connectionString, bool enabled) => Host(connectionString, enabled, password);

    private static IHost Host(string connectionString, bool enabled, string? developmentPassword)
    {
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            EnvironmentName = Environments.Development
        });
        builder.Configuration["ConnectionStrings:Laboratories"] = connectionString;
        builder.Configuration["ConnectionStrings:Identity"] = connectionString;
        builder.Configuration[DevelopmentAccountSeeder.PasswordConfigKey] = developmentPassword;
        builder.Configuration[LaboratoryDemoSeed.EnabledSetting] = enabled ? "true" : "false";
        builder.Services.AddLaboratoriesPersistence(connectionString);
        builder.Services.AddRevisionSecurityPersistence(connectionString);
        builder.Services.AddDbContext<PlatformIdentityDbContext>(options => options.UseNpgsql(connectionString,
            postgres => postgres.MigrationsHistoryTable("__EFMigrationsHistory", PlatformIdentityDbContext.SchemaName)));
        builder.Services.AddSingleton<IPasswordHasher, BCryptPasswordHasher>();
        return builder.Build();
    }

    /// <summary>What Development does before the REV-05 seed: Identity migrations and the four development accounts.</summary>
    private static async Task PrepareIdentityAsync(IHost host)
    {
        await using (var scope = host.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<PlatformIdentityDbContext>().Database.MigrateAsync();
        await host.Services.SeedDevelopmentAccountsAsync();
    }

    private static LaboratoriesDbContext Laboratories(string connectionString) =>
        new(new DbContextOptionsBuilder<LaboratoriesDbContext>()
            .UseNpgsql(connectionString, postgres =>
                postgres.MigrationsHistoryTable("__EFMigrationsHistory", LaboratoriesDbContext.SchemaName))
            .Options);

    private static async Task<(int Grants, int Revisions, int Operations, int Decisions)> Snapshot(string connectionString)
    {
        await using var grants = new RevisionSecurityDbContext(new DbContextOptionsBuilder<RevisionSecurityDbContext>()
            .UseNpgsql(connectionString).Options);
        await using var db = Laboratories(connectionString);
        return (await grants.Permissions.CountAsync(grant => grant.CourseId == LaboratoryDemoSeed.DemoCourseId),
            await db.LabRevisions.CountAsync(), await db.ReviewOperations.CountAsync(),
            await db.RevisionDecisions.CountAsync());
    }
}
