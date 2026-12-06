using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Platform.Api.Modules.LabLocalization.Infrastructure;
using Platform.Api.Security.RevisionAuthorization;
using Platform.LabLocalization.Application;
using Platform.LabLocalization.Domain;
using Platform.LabLocalization.Infrastructure.Persistence;
using Platform.Laboratories.Domain.Enums;
using Platform.Laboratories.Domain.Rules;
using Platform.Laboratories.Infrastructure.Composition;
using Platform.Laboratories.Infrastructure.Persistence;
using Platform.LabVisibility.Domain;
using Platform.LabVisibility.Infrastructure.Persistence;
using Testcontainers.PostgreSql;

namespace Platform.Laboratories.IntegrationTests;

/// <summary>
/// LAB-07 demo podaci (scripts/lab07/seed.sql) nad pravim PostgreSQL-om sa svim migracijama: isti SQL koji
/// pokreće seed.ps1. Provera ide kroz pravi reader REV revizija i PostgreSQL skladište prevoda.
/// </summary>
[TestFixture, Category("Integration"), Category("LAB-07"), NonParallelizable]
public sealed class LabLocalizationSeedTests
{
    private static readonly Guid Lab = Guid.Parse("77777777-7777-7777-7777-777777777777");
    private static readonly Guid Published = Guid.Parse("07070707-0000-4000-8000-000000000001");
    private static readonly Guid Draft = Guid.Parse("07070707-0000-4000-8000-000000000002");

    private readonly PostgreSqlContainer database = new PostgreSqlBuilder("postgres:17-alpine")
        .WithDatabase("lab07_seed").WithUsername("lab07_seed").WithPassword(Guid.NewGuid().ToString("N")).Build();
    private ServiceProvider services = null!;

    [OneTimeSetUp]
    public async Task Start()
    {
        await database.StartAsync();
        var connection = database.GetConnectionString();
        services = new ServiceCollection()
            .AddLaboratoriesPersistence(connection)
            .AddRevisionSecurityPersistence(connection)
            .BuildServiceProvider();
        await using (var laboratories = await services.GetRequiredService<IDbContextFactory<LaboratoriesDbContext>>()
                         .CreateDbContextAsync())
            await laboratories.Database.MigrateAsync();
        using (var scope = services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<RevisionSecurityDbContext>().Database.MigrateAsync();
        await PostgresLabLocalizationRepository.MigrateAsync(connection);
        await using (var visibility = new LabVisibilityDbContext(new DbContextOptionsBuilder<LabVisibilityDbContext>()
                         .UseNpgsql(connection, postgres => postgres.MigrationsHistoryTable(
                             "__EFMigrationsHistory", LabVisibilityDbContext.Schema)).Options))
            await visibility.Database.MigrateAsync();

        // Dva puta: drugo pokretanje ne sme ništa da promeni ni da padne.
        await RunSeed();
        await RunSeed();
    }

    [OneTimeTearDown]
    public async Task Stop()
    {
        if (services is not null) await services.DisposeAsync();
        await database.DisposeAsync();
    }

    [Test]
    public async Task Seed_SerbianAndEnglishShowTheSameRevisionAndEvaluator()
    {
        var content = new GetLabContent(Reader(), Translations());

        var serbian = (await content.ExecuteAsync(Lab, "sr")).Value;
        var english = (await content.ExecuteAsync(Lab, "en")).Value;

        Assert.Multiple(() =>
        {
            Assert.That(serbian.RevisionId, Is.EqualTo(Published));
            Assert.That(english.RevisionId, Is.EqualTo(Published));
            Assert.That(serbian.EvaluatorVersion, Is.EqualTo("event-set-v1"));
            Assert.That(english.EvaluatorVersion, Is.EqualTo(serbian.EvaluatorVersion));
            Assert.That((serbian.Language, serbian.Title), Is.EqualTo((LabLanguage.Sr, "Analiza neuspešnih prijava")));
            Assert.That((english.Language, english.Title), Is.EqualTo((LabLanguage.En, "Failed login analysis")));
        });
    }

    [Test]
    public async Task Seed_AddsADraftThatAcceptsALiveTranslation()
    {
        var draft = await Reader().FindForLabAsync(Lab, Draft);

        Assert.That(draft, Is.Not.Null);
        Assert.That(draft!.IsDraft, Is.True);
        Assert.That(await Translations().GetAsync(Draft, LabLanguage.En), Is.Null);
    }

    [Test]
    public async Task Seed_PublishedRevisionHasTheShapeOfTheRevFlow()
    {
        await using var db = await services.GetRequiredService<IDbContextFactory<LaboratoriesDbContext>>()
            .CreateDbContextAsync();
        var revision = await db.LabRevisions.AsNoTracking().SingleAsync(value => value.Id == Published);
        var operations = await db.ReviewOperations.AsNoTracking()
            .Where(value => value.RevisionId == Published).OrderBy(value => value.Version).ToListAsync();
        var decision = await db.RevisionDecisions.AsNoTracking().SingleAsync(value => value.RevisionId == Published);
        var policy = await db.CoursePublishPolicies.AsNoTracking().SingleAsync(value => value.CourseId == revision.CourseId);

        var snapshot = operations.Last().Snapshot!;
        Assert.Multiple(() =>
        {
            Assert.That((revision.Status, revision.RowVersion), Is.EqualTo((LabRevisionStatus.Published, 3L)));
            Assert.That(operations.Select(value => value.Action), Is.EqualTo(new[] { "submit", "approve" }));
            Assert.That(operations.Last().Number, Is.EqualTo(1));
            Assert.That(RevisionContentHash.Compute(snapshot),
                Is.EqualTo(new RevisionContentHash.ComputationResult.Success(revision.ContentHash)));
            // Kurs traži nezavisno odobrenje: recenzent nije autor.
            Assert.That(policy.RequiresIndependentApproval, Is.True);
            Assert.That(decision.ReviewerId, Is.Not.EqualTo(revision.AuthorId));
        });
    }

    [Test]
    public async Task Seed_DemoLaboratoryIsPublishedInLabVisibility()
    {
        var content = await new EfLabPublicContentReader(new VisibilityContexts(database.GetConnectionString()))
            .GetAsync(Lab);

        Assert.That(content?.State, Is.EqualTo(LabVisibilityState.Published));
    }

    [Test]
    public async Task Seed_SecondRunChangesNothing()
    {
        await RunSeed();

        Assert.Multiple(async () =>
        {
            Assert.That(await Count("SELECT count(*) FROM laboratories.\"LabRevisions\""), Is.EqualTo(2));
            Assert.That(await Count("SELECT count(*) FROM laboratories.\"ReviewOperations\""), Is.EqualTo(2));
            Assert.That(await Count("SELECT count(*) FROM lab_localization.translations"), Is.EqualTo(1));
            Assert.That(await Count("SELECT count(*) FROM revision_security.\"CoursePermissions\""), Is.EqualTo(8));
            Assert.That(await Count("SELECT count(*) FROM lab_visibility.lab_public_content"), Is.EqualTo(1));
        });
    }

    private sealed class VisibilityContexts(string connection) : IDbContextFactory<LabVisibilityDbContext>
    {
        public LabVisibilityDbContext CreateDbContext() =>
            new(new DbContextOptionsBuilder<LabVisibilityDbContext>().UseNpgsql(connection).Options);
    }

    private StoredLabRevisionReader Reader() =>
        new(services.GetRequiredService<IDbContextFactory<LaboratoriesDbContext>>());

    private PostgresLabLocalizationRepository Translations() =>
        new(database.GetConnectionString(), TimeProvider.System, new RevisionDraftLock());

    private async Task<long> Count(string sql)
    {
        await using var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return (long)(await command.ExecuteScalarAsync())!;
    }

    // seed.sql je pisan za psql; psql meta-komande (\set) se ovde izostavljaju, a BEGIN/COMMIT ostaju.
    private async Task RunSeed()
    {
        var lines = await File.ReadAllLinesAsync(SeedPath());
        var sql = string.Join('\n', lines.Where(line => !line.TrimStart().StartsWith('\\')));
        await using var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private static string SeedPath()
    {
        for (var directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
             directory is not null;
             directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "scripts", "lab07", "seed.sql");
            if (File.Exists(candidate)) return candidate;
        }

        throw new FileNotFoundException("scripts/lab07/seed.sql was not found above the test directory.");
    }
}
