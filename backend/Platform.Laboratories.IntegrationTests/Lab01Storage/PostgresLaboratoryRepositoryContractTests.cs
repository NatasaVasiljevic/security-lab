using Microsoft.EntityFrameworkCore;
using Platform.Api.Modules.Laboratories.Application;
using Platform.Api.Modules.Laboratories.Infrastructure;
using Platform.LaboratoryPersistence.Infrastructure.Persistence;
using Testcontainers.PostgreSql;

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
}
