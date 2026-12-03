using Microsoft.EntityFrameworkCore;
using Platform.Api.Modules.Laboratories.Application;
using Platform.Api.Modules.Laboratories.Infrastructure;
using Platform.LaboratoryPersistence.Infrastructure.Persistence;
using Testcontainers.PostgreSql;
using Platform.Api.Modules.Laboratories.Domain;

namespace Platform.Laboratories.IntegrationTests.Lab01Storage;

// LAB-01 (KT2): isti ugovor nad PostgreSQL implementacijom (adapter Tima 20).
// Baza je privremena (Testcontainers) i postoji samo dok traje ovaj skup testova.
// Svaki novi pristup otvara novi DbContext, pa se citanje zaista radi iz baze, a ne iz memorije konteksta.
[TestFixture, Category("Integration"), Category("LAB-01"), NonParallelizable]
public sealed class PostgresLaboratoryRepositoryContractTests : LaboratoryRepositoryContract
{
    private readonly PostgreSqlContainer _database = new PostgreSqlBuilder("postgres:17-alpine")
        .WithDatabase("lab01_contract").WithUsername("lab01_tests").WithPassword(Guid.NewGuid().ToString("N")).Build();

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
        return new PostgresLaboratoryRepository(new PostgresLaboratoryStore(context));
    }

    private LaboratoryDbContext NewContext() =>
        new(new DbContextOptionsBuilder<LaboratoryDbContext>().UseNpgsql(_database.GetConnectionString()).Options);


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

        Assert.That(addResult.Status, Is.EqualTo(RepositoryStatus.Ok));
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
    Assert.That(results.All(r => r.IsSuccess), Is.True,
        string.Join(", ", results.Select(r => r.Status)));

    int[] returnedNumbers = results
        .Select(r => r.Value!.Number)
        .OrderBy(n => n)
        .ToArray();

    Assert.That(returnedNumbers,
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

}
