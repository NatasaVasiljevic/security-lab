using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Platform.Api.Development;
using Platform.Api.Modules.Laboratories.Infrastructure;
using Platform.Api.Modules.RevisionReviews;
using Platform.Api.Security.RevisionAuthorization;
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
    private readonly PostgreSqlContainer database = new PostgreSqlBuilder("postgres:17-alpine")
        .WithDatabase("rev05_demo_seed")
        .WithUsername("rev05_demo_seed")
        .WithPassword(Guid.NewGuid().ToString("N"))
        .Build();

    [OneTimeSetUp]
    public Task StartDatabase() => database.StartAsync();

    [OneTimeTearDown]
    public async Task StopDatabase() => await database.DisposeAsync();

    [Test]
    public async Task EmptyDatabase_MigratesAndSeedsEveryDemoCase_AndRestartAddsNothing()
    {
        using var host = Host(database.GetConnectionString(), enabled: true);

        Assert.That(await host.Services.ApplyRevisionMigrationsAsync(), Is.True);
        await host.Services.SeedCoursePublishPoliciesAsync();
        await host.Services.SeedRevisionReviewDemoAsync();
        var first = await Snapshot();

        Assert.That(await host.Services.ApplyRevisionMigrationsAsync(), Is.True);
        await host.Services.SeedCoursePublishPoliciesAsync();
        await host.Services.SeedRevisionReviewDemoAsync();
        var second = await Snapshot();

        await using var db = Laboratories();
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
    public async Task WithoutLabDemo_DoesNotMigrateOrSeed()
    {
        await using var empty = new PostgreSqlBuilder("postgres:17-alpine")
            .WithDatabase("rev05_demo_off").WithUsername("rev05_demo_off")
            .WithPassword(Guid.NewGuid().ToString("N")).Build();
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

    private static IHost Host(string connectionString, bool enabled)
    {
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            EnvironmentName = Environments.Development
        });
        builder.Configuration["ConnectionStrings:Laboratories"] = connectionString;
        builder.Configuration[LaboratoryDemoSeed.EnabledSetting] = enabled ? "true" : "false";
        builder.Services.AddLaboratoriesPersistence(connectionString);
        builder.Services.AddRevisionSecurityPersistence(connectionString);
        return builder.Build();
    }

    private LaboratoriesDbContext Laboratories() => new(new DbContextOptionsBuilder<LaboratoriesDbContext>()
        .UseNpgsql(database.GetConnectionString(), postgres =>
            postgres.MigrationsHistoryTable("__EFMigrationsHistory", LaboratoriesDbContext.SchemaName))
        .Options);

    private async Task<(int Grants, int Revisions, int Operations, int Decisions)> Snapshot()
    {
        await using var grants = new RevisionSecurityDbContext(new DbContextOptionsBuilder<RevisionSecurityDbContext>()
            .UseNpgsql(database.GetConnectionString()).Options);
        await using var db = Laboratories();
        return (await grants.Permissions.CountAsync(grant => grant.CourseId == LaboratoryDemoSeed.DemoCourseId),
            await db.LabRevisions.CountAsync(), await db.ReviewOperations.CountAsync(),
            await db.RevisionDecisions.CountAsync());
    }
}
