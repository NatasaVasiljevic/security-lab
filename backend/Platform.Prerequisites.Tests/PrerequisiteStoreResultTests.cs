using Microsoft.EntityFrameworkCore;
using Platform.LaboratoryPersistence.Infrastructure.Persistence;
using Platform.Prerequisites.Domain;
using Platform.Prerequisites.Infrastructure;

namespace Platform.Prerequisites.Tests;

public class PrerequisiteStoreResultTests
{
    // No server is started: invalid input must be rejected before any database access.
    private static LaboratoryDbContext DisconnectedContext() => new(
        new DbContextOptionsBuilder<LaboratoryDbContext>()
            .UseNpgsql("Host=127.0.0.1;Port=1;Database=lab06_guard;Username=test;Password=test;Timeout=1")
            .Options);

    [TestCase("self")]
    [TestCase("empty-source")]
    [TestCase("empty-target")]
    public async Task DirectStore_InvalidPrerequisite_ReturnsFailureWithoutDatabase(string kind)
    {
        await using var db = DisconnectedContext();
        var store = new PostgresLaboratoryStore(db);
        var source = kind == "empty-source" ? Guid.Empty : Guid.NewGuid();
        var target = kind == "self" ? source : kind == "empty-target" ? Guid.Empty : Guid.NewGuid();

        var result = await store.AddAsync(source, target);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccess, Is.False);
            Assert.That(db.ChangeTracker.Entries(), Is.Empty);
            Assert.That(db.Database.CurrentTransaction, Is.Null);
        });
    }

    [Test]
    public async Task DirectStore_NullLockAction_ReturnsFailureWithoutTransaction()
    {
        await using var db = DisconnectedContext();
        var result = await new PostgresLaboratoryStore(db).RunInPrerequisiteLockAsync<bool>(null!);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccess, Is.False);
            Assert.That(db.Database.CurrentTransaction, Is.Null);
        });
    }

    [Test]
    public async Task MemoryRepository_InvalidInputs_ReturnFailuresWithoutMutations()
    {
        var repository = new InMemoryPrerequisiteRepository();
        var added = await repository.AddAsync(null!);
        var removed = await repository.RemoveAsync(null!);
        var read = await repository.GetForLaboratoryAsync(Guid.Empty);
        var remaining = await repository.GetForLaboratoryAsync(Guid.NewGuid());

        Assert.Multiple(() =>
        {
            Assert.That(added.Error, Is.EqualTo(PrerequisiteRepositoryError.InvalidPrerequisite));
            Assert.That(removed.Error, Is.EqualTo(PrerequisiteRepositoryError.InvalidPrerequisite));
            Assert.That(read.Error, Is.EqualTo(PrerequisiteRepositoryError.InvalidPrerequisite));
            Assert.That(remaining.IsSuccess, Is.True);
            Assert.That(remaining.Value, Is.Empty);
        });
    }
}
