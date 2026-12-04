
using Microsoft.EntityFrameworkCore;
using Platform.Api.Modules.Laboratories.Application;
using Platform.Api.Modules.Laboratories.Domain;
using Platform.Api.Modules.Laboratories.Infrastructure;
using Platform.LaboratoryPersistence.Infrastructure.Persistence;
using Testcontainers.PostgreSql;

namespace Platform.Laboratories.IntegrationTests.Lab01Storage;

// LAB-01 (KT2): isti ugovor nad PostgreSQL implementacijom (adapter Tima 20).
// Baza je privremena (Testcontainers) i postoji samo dok traje ovaj skup testova.
// Svaki novi pristup otvara novi DbContext, pa se citanje zaista radi iz baze,
// a ne iz memorije konteksta.
[TestFixture, Category("Integration"), Category("LAB-01"), NonParallelizable]
public sealed class PostgresLaboratoryRepositoryContractTests : LaboratoryRepositoryContract
{
    private readonly PostgreSqlContainer _database =
        new PostgreSqlBuilder("postgres:17-alpine")
            .WithDatabase("lab01_contract")
            .WithUsername("lab01_tests")
            .WithPassword(Guid.NewGuid().ToString("N"))
            .Build();

    private readonly List<LaboratoryDbContext> _openContexts = new();

    [OneTimeSetUp]
    public async Task StartDatabase()
    {
        await _database.StartAsync();

        await using LaboratoryDbContext context = NewContext();
        await context.Database.MigrateAsync();
    }

    [OneTimeTearDown]
    public async Task StopDatabase()
    {
        await _database.DisposeAsync();
    }

    [TearDown]
    public async Task CloseContexts()
    {
        foreach (LaboratoryDbContext context in _openContexts)
        {
            await context.DisposeAsync();
        }

        _openContexts.Clear();
    }

    protected override ILaboratoryRepository CreateRepository() => Open();

    protected override ILaboratoryRepository Reopen() => Open();

    private ILaboratoryRepository Open()
    {
        LaboratoryDbContext context = NewContext();
        _openContexts.Add(context);

        return new PostgresLaboratoryRepository(
            new PostgresLaboratoryStore(context));
    }

    private LaboratoryDbContext NewContext() =>
        new(
            new DbContextOptionsBuilder<LaboratoryDbContext>()
                .UseNpgsql(_database.GetConnectionString())
                .Options);

    [Test]
    public async Task ConcurrentRevisions_TenRequests_CreateNumbersOneToTen()
    {
        var created = Laboratory.Create(
            Guid.NewGuid(),
            "Concurrent revisions test",
            Guid.NewGuid());

        Assert.That(created.IsSuccess, Is.True);

        Laboratory laboratory = created.Laboratory!;

        // First persist the laboratory.
        await using (var setupDb = NewContext())
        {
            var setupRepository = new PostgresLaboratoryRepository(
                new PostgresLaboratoryStore(setupDb));

            var addResult = await setupRepository.AddAsync(laboratory);

            Assert.That(
                addResult.Status,
                Is.EqualTo(RepositoryStatus.Ok));
        }

        // All ten requests wait for the same start signal.
        var start = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        Task<RepositoryResult<LabRevision>>[] requests =
            Enumerable.Range(0, 10)
                .Select(async _ =>
                {
                    await start.Task;

                    // Each request gets its own DbContext.
                    await using var db = NewContext();

                    var repository = new PostgresLaboratoryRepository(
                        new PostgresLaboratoryStore(db));

                    return await repository.AddRevisionAsync(laboratory.Id);
                })
                .ToArray();

        start.SetResult(true);

        RepositoryResult<LabRevision>[] results =
            await Task.WhenAll(requests);

        // Verify that every request succeeded.
        Assert.That(results, Has.Length.EqualTo(10));

        Assert.That(
            results.All(r => r.IsSuccess),
            Is.True,
            string.Join(", ", results.Select(r => r.Status)));

        int[] returnedNumbers = results
            .Select(r => r.Value!.Number)
            .OrderBy(n => n)
            .ToArray();

        Assert.That(
            returnedNumbers,
            Is.EqualTo(Enumerable.Range(1, 10).ToArray()));

        // Independently verify persisted database records.
        await using var verifyDb = NewContext();

        var persisted = await verifyDb.LabRevisions
            .AsNoTracking()
            .Where(r => r.LaboratoryId == laboratory.Id)
            .OrderBy(r => r.Number)
            .ToListAsync();

        Assert.That(persisted, Has.Count.EqualTo(10));

        Assert.That(
            persisted.Select(r => r.Number).ToArray(),
            Is.EqualTo(Enumerable.Range(1, 10).ToArray()));

        Assert.That(
            persisted.Select(r => r.Id).Distinct().Count(),
            Is.EqualTo(10));

        Assert.That(
            persisted.Select(r => r.Id),
            Is.EquivalentTo(results.Select(r => r.Value!.Id)));
    }

    [Test]
    public async Task AddRevision_WhenSerializationAlwaysFails_ReturnsUnavailable()
    {
        var created = Laboratory.Create(
            Guid.NewGuid(),
            "Retry exhaustion test",
            Guid.NewGuid());

        Assert.That(created.IsSuccess, Is.True);

        Laboratory laboratory = created.Laboratory!;

        await using (var setupDb = NewContext())
        {
            var repository = new PostgresLaboratoryRepository(
                new PostgresLaboratoryStore(setupDb));

            var result = await repository.AddAsync(laboratory);

            Assert.That(
                result.Status,
                Is.EqualTo(RepositoryStatus.Ok));
        }

        // Force PostgreSQL to return SQLSTATE 40001 on every revision insert.
        // This is a real database error, not a mocked exception.
        await using (var setupDb = NewContext())
        {
            await setupDb.Database.ExecuteSqlRawAsync("""
                CREATE FUNCTION authoring.force_revision_conflict_test()
                RETURNS trigger
                LANGUAGE plpgsql
                AS $$
                BEGIN
                    RAISE EXCEPTION USING
                        ERRCODE = '40001',
                        MESSAGE = 'Forced serialization failure for integration test';
                END;
                $$;
                """);

            await setupDb.Database.ExecuteSqlRawAsync("""
                CREATE TRIGGER force_revision_conflict_test
                BEFORE INSERT ON authoring.lab_revisions
                FOR EACH ROW
                EXECUTE FUNCTION authoring.force_revision_conflict_test();
                """);
        }

        try
        {
            await using var db = NewContext();

            var repository = new PostgresLaboratoryRepository(
                new PostgresLaboratoryStore(db));

            var result = await repository.AddRevisionAsync(laboratory.Id);

            Assert.Multiple(() =>
            {
                Assert.That(
                    result.Status,
                    Is.EqualTo(RepositoryStatus.Unavailable));

                Assert.That(result.IsSuccess, Is.False);
                Assert.That(result.Value, Is.Null);
            });

            // No partial revision may survive failed transactions.
            await using var verifyDb = NewContext();

            int count = await verifyDb.LabRevisions
                .AsNoTracking()
                .CountAsync(r => r.LaboratoryId == laboratory.Id);

            Assert.That(count, Is.Zero);
        }
        finally
        {
            // Restore the isolated test database, even if assertions fail.
            await using var cleanupDb = NewContext();

            await cleanupDb.Database.ExecuteSqlRawAsync("""
                DROP TRIGGER IF EXISTS force_revision_conflict_test
                ON authoring.lab_revisions;
                """);

            await cleanupDb.Database.ExecuteSqlRawAsync("""
                DROP FUNCTION IF EXISTS
                authoring.force_revision_conflict_test();
                """);
        }
    }

    [Test]
    public async Task AddRevision_WhenNumberIsIntMaxValue_ReturnsUnavailable()
    {
        var created = Laboratory.Create(
            Guid.NewGuid(),
            "Maximum revision number test",
            Guid.NewGuid());

        Assert.That(created.IsSuccess, Is.True);

        Laboratory laboratory = created.Laboratory!;

        // Create the laboratory in the actual PostgreSQL database.
        await using (var setupDb = NewContext())
        {
            var repository = new PostgresLaboratoryRepository(
                new PostgresLaboratoryStore(setupDb));

            var result = await repository.AddAsync(laboratory);

            Assert.That(
                result.Status,
                Is.EqualTo(RepositoryStatus.Ok));
        }

        Guid maxRevisionId = Guid.NewGuid();

        // Seed the maximum possible revision number directly.
        await using (var setupDb = NewContext())
        {
            await setupDb.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO authoring.lab_revisions
                    ("Id", "LaboratoryId", "Number")
                VALUES
                    ({maxRevisionId}, {laboratory.Id}, {int.MaxValue})
                """);
        }

        // The repository must return a controlled failure, not overflow.
        await using (var db = NewContext())
        {
            var repository = new PostgresLaboratoryRepository(
                new PostgresLaboratoryStore(db));

            var result = await repository.AddRevisionAsync(laboratory.Id);

            Assert.Multiple(() =>
            {
                Assert.That(
                    result.Status,
                    Is.EqualTo(RepositoryStatus.Unavailable));

                Assert.That(result.IsSuccess, Is.False);
                Assert.That(result.Value, Is.Null);
            });
        }

        // Verify no new revision was inserted.
        await using var verifyDb = NewContext();

        var persisted = await verifyDb.LabRevisions
            .AsNoTracking()
            .Where(r => r.LaboratoryId == laboratory.Id)
            .ToListAsync();

        Assert.That(persisted, Has.Count.EqualTo(1));
        Assert.That(persisted[0].Id, Is.EqualTo(maxRevisionId));
        Assert.That(persisted[0].Number, Is.EqualTo(int.MaxValue));
    }


[Test]
public async Task AddRevision_WhenAlreadyCancelled_ReturnsUnavailable()
{
    using var cts = new CancellationTokenSource();
    cts.Cancel();

    await using var db = NewContext();

    var repository = new PostgresLaboratoryRepository(
        new PostgresLaboratoryStore(db));

    // Cancellation must return a controlled repository result.
    var result = await repository.AddRevisionAsync(
        Guid.NewGuid(), cts.Token);

    Assert.Multiple(() =>
    {
        Assert.That(result.Status,
            Is.EqualTo(RepositoryStatus.Unavailable));

        Assert.That(result.IsSuccess, Is.False);
        Assert.That(result.Value, Is.Null);
    });
}

[Test]
public async Task AddRevision_WhenCancelledDuringRetries_ReturnsUnavailable()
{
    var created = Laboratory.Create(
        Guid.NewGuid(),
        "Cancellation during retries test",
        Guid.NewGuid());

    Assert.That(created.IsSuccess, Is.True);

    Laboratory laboratory = created.Laboratory!;

    await using (var setupDb = NewContext())
    {
        var repository = new PostgresLaboratoryRepository(
            new PostgresLaboratoryStore(setupDb));

        var result = await repository.AddAsync(laboratory);

        Assert.That(result.Status, Is.EqualTo(RepositoryStatus.Ok));
    }

    // Force retryable PostgreSQL conflicts to exercise the retry path.
    await using (var setupDb = NewContext())
    {
        await setupDb.Database.ExecuteSqlRawAsync("""
            CREATE FUNCTION authoring.force_cancellation_retry_test()
            RETURNS trigger
            LANGUAGE plpgsql
            AS $$
            BEGIN
                RAISE EXCEPTION USING
                    ERRCODE = '40001',
                    MESSAGE = 'Forced conflict for cancellation test';
            END;
            $$;
            """);

        await setupDb.Database.ExecuteSqlRawAsync("""
            CREATE TRIGGER force_cancellation_retry_test
            BEFORE INSERT ON authoring.lab_revisions
            FOR EACH ROW
            EXECUTE FUNCTION authoring.force_cancellation_retry_test();
            """);
    }

    try
    {
        using var cts = new CancellationTokenSource();

        await using var db = NewContext();

        var repository = new PostgresLaboratoryRepository(
            new PostgresLaboratoryStore(db));

        // Start the operation first, then cancel while it retries.
        cts.CancelAfter(TimeSpan.FromMilliseconds(150));

        var result = await repository.AddRevisionAsync(
            laboratory.Id, cts.Token);

        Assert.Multiple(() =>
        {
            Assert.That(cts.IsCancellationRequested, Is.True);
            Assert.That(result.Status,
                Is.EqualTo(RepositoryStatus.Unavailable));
            Assert.That(result.IsSuccess, Is.False);
            Assert.That(result.Value, Is.Null);
        });

        // Failed transactions must not leave persisted revisions.
        await using var verifyDb = NewContext();

        int count = await verifyDb.LabRevisions
            .AsNoTracking()
            .CountAsync(r => r.LaboratoryId == laboratory.Id);

        Assert.That(count, Is.Zero);
    }
    finally
    {
        await using var cleanupDb = NewContext();

        await cleanupDb.Database.ExecuteSqlRawAsync("""
            DROP TRIGGER IF EXISTS force_cancellation_retry_test
            ON authoring.lab_revisions;
            """);

        await cleanupDb.Database.ExecuteSqlRawAsync("""
            DROP FUNCTION IF EXISTS
            authoring.force_cancellation_retry_test();
            """);
    }
}

}
