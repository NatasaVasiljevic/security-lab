using Microsoft.EntityFrameworkCore;
using NUnit.Framework;
using Platform.LaboratoryPersistence.Infrastructure.Persistence;
using Platform.LaboratoryPersistence.Infrastructure.Persistence.Entities;
using Platform.Prerequisites.Domain;
using Platform.Prerequisites.Infrastructure;

namespace Platform.Prerequisites.Tests;

[TestFixture]
[Category("Integration")]
[NonParallelizable]
public class PrerequisiteDatabaseTests
{
    // Dedicated TEST database only. Never point this at a shared or production database.
    public const string ConnectionVariable = "LAB06_TEST_POSTGRES";

    private readonly List<Guid> _createdLabs = new();

    private static string? ConnectionString =>
        Environment.GetEnvironmentVariable(ConnectionVariable);

    [OneTimeSetUp]
    public async Task PrepareDatabase()
    {
        if (string.IsNullOrWhiteSpace(ConnectionString))
        {
            Assert.Ignore($"{ConnectionVariable} nije podesen; testovi sa bazom su preskoceni.");
        }

        await using LaboratoryDbContext db = CreateContext();
        await db.Database.MigrateAsync();
    }

    [TearDown]
    public async Task DeleteTestLaboratories()
    {
        if (_createdLabs.Count == 0)
        {
            return;
        }

        Guid[] ids = _createdLabs.ToArray();
        _createdLabs.Clear();

        await using LaboratoryDbContext db = CreateContext();

        await db.LabPrerequisites
            .Where(x => ids.Contains(x.LaboratoryId) ||
                        ids.Contains(x.PrerequisiteLabId))
            .ExecuteDeleteAsync();

        await db.Laboratories
            .Where(x => ids.Contains(x.Id))
            .ExecuteDeleteAsync();
    }

    [Test]
    public async Task AddAsync_CycleInDatabase_IsRejected()
    {
        Guid labA = await CreateLaboratoryAsync();
        Guid labB = await CreateLaboratoryAsync();

        await using LaboratoryDbContext db = CreateContext();

        var adapter = new LabPrerequisiteStoreAdapter(
            new PostgresLaboratoryStore(db));

        var first = await adapter.AddAsync(
            LabPrerequisite.Create(labA, labB).Value!);

        var second = await adapter.AddAsync(
            LabPrerequisite.Create(labB, labA).Value!);

        int saved = await CountEdgesAsync(labA, labB);

        Assert.Multiple(() =>
        {
            Assert.That(first.IsSuccess, Is.True);
            Assert.That(first.Value,
                Is.EqualTo(AddPrerequisiteResult.Added));

            Assert.That(second.IsSuccess, Is.True);
            Assert.That(second.Value,
                Is.EqualTo(AddPrerequisiteResult.WouldCreateCycle));

            Assert.That(saved, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task AddAsync_WaitsWhilePrerequisiteLockIsHeld()
    {
        Guid labA = await CreateLaboratoryAsync();
        Guid labB = await CreateLaboratoryAsync();

        await using LaboratoryDbContext holderDb = CreateContext();

        await using var holder =
            await holderDb.Database.BeginTransactionAsync();

        await holderDb.Database.ExecuteSqlAsync(
            $"SELECT pg_advisory_xact_lock({PostgresLaboratoryStore.PrerequisiteLockKey})");

        await using LaboratoryDbContext teacherDb = CreateContext();

        var teacher = new LabPrerequisiteStoreAdapter(
            new PostgresLaboratoryStore(teacherDb));

        var addTask = teacher.AddAsync(
            LabPrerequisite.Create(labA, labB).Value!);

        Task finishedFirst = await Task.WhenAny(
            addTask,
            Task.Delay(TimeSpan.FromSeconds(1)));

        bool finishedWhileLocked = finishedFirst == addTask;

        int savedWhileLocked =
            await CountEdgesAsync(labA, labB);

        await holder.CommitAsync();

        var result = await addTask;

        int savedAfterRelease =
            await CountEdgesAsync(labA, labB);

        Assert.Multiple(() =>
        {
            Assert.That(finishedWhileLocked, Is.False,
                "Upis je prosao dok je kljuc bio zauzet.");

            Assert.That(savedWhileLocked, Is.EqualTo(0));

            Assert.That(result.IsSuccess, Is.True);
            Assert.That(result.Value,
                Is.EqualTo(AddPrerequisiteResult.Added));

            Assert.That(savedAfterRelease, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task RunInPrerequisiteLockAsync_InsideExistingTransaction_TakesLock()
    {
        await using LaboratoryDbContext db = CreateContext();

        var store = new PostgresLaboratoryStore(db);

        await using var transaction =
            await db.Database.BeginTransactionAsync();

        var lockResult =
            await store.RunInPrerequisiteLockAsync(
                _ => IsLockFreeAsync());

        bool transactionStillOpen =
            db.Database.CurrentTransaction is not null;

        await transaction.RollbackAsync();

        bool lockFreeAfter = await IsLockFreeAsync();

        Assert.Multiple(() =>
        {
            Assert.That(lockResult.IsSuccess, Is.True);
            Assert.That(lockResult.Value, Is.False,
                "Kljuc nije uzet u postojecoj transakciji.");

            Assert.That(transactionStillOpen, Is.True,
                "Postojeca transakcija ne sme biti zatvorena.");

            Assert.That(lockFreeAfter, Is.True);
        });
    }

    [Test]
    public async Task AddAsync_TwoTeachersAtSameTime_OnlyOneDirectionIsSaved()
    {
        for (int attempt = 0; attempt < 5; attempt++)
        {
            Guid labA = await CreateLaboratoryAsync();
            Guid labB = await CreateLaboratoryAsync();

            await using LaboratoryDbContext firstDb = CreateContext();
            await using LaboratoryDbContext secondDb = CreateContext();

            var firstTeacher = new LabPrerequisiteStoreAdapter(
                new PostgresLaboratoryStore(firstDb));

            var secondTeacher = new LabPrerequisiteStoreAdapter(
                new PostgresLaboratoryStore(secondDb));

            var results = await Task.WhenAll(
                firstTeacher.AddAsync(
                    LabPrerequisite.Create(labA, labB).Value!),

                secondTeacher.AddAsync(
                    LabPrerequisite.Create(labB, labA).Value!));

            int saved = await CountEdgesAsync(labA, labB);

            Assert.Multiple(() =>
            {
                Assert.That(
                    results.All(result => result.IsSuccess),
                    Is.True);

                Assert.That(
                    results.Select(result => result.Value),
                    Is.EquivalentTo(new[]
                    {
                        AddPrerequisiteResult.Added,
                        AddPrerequisiteResult.WouldCreateCycle
                    }));

                Assert.That(saved, Is.EqualTo(1));
            });
        }
    }

    [Test]
    public async Task RemoveAsync_ExistingPrerequisite_IsDeletedFromDatabase()
    {
        Guid labA = await CreateLaboratoryAsync();
        Guid labB = await CreateLaboratoryAsync();

        await using LaboratoryDbContext db = CreateContext();

        var adapter = new LabPrerequisiteStoreAdapter(
            new PostgresLaboratoryStore(db));

        var prerequisite =
            LabPrerequisite.Create(labA, labB).Value!;

        var added = await adapter.AddAsync(prerequisite);

        Assert.That(added.IsSuccess, Is.True);
        Assert.That(added.Value,
            Is.EqualTo(AddPrerequisiteResult.Added));

        var removed = await adapter.RemoveAsync(prerequisite);

        int remaining = await CountEdgesAsync(labA, labB);

        Assert.Multiple(() =>
        {
            Assert.That(removed.IsSuccess, Is.True);
            Assert.That(removed.Value, Is.True);
            Assert.That(remaining, Is.EqualTo(0));
        });
    }

    private static LaboratoryDbContext CreateContext()
    {
        DbContextOptions<LaboratoryDbContext> options =
            new DbContextOptionsBuilder<LaboratoryDbContext>()
                .UseNpgsql(ConnectionString, npgsql =>
                    npgsql.MigrationsHistoryTable(
                        "__EFMigrationsHistory", "authoring"))
                .Options;

        return new LaboratoryDbContext(options);
    }

    private static async Task<bool> IsLockFreeAsync()
    {
        await using LaboratoryDbContext probe = CreateContext();

        return await probe.Database
            .SqlQuery<bool>(
                $"SELECT pg_try_advisory_xact_lock({PostgresLaboratoryStore.PrerequisiteLockKey}) AS \"Value\"")
            .SingleAsync();
    }

    private async Task<Guid> CreateLaboratoryAsync()
    {
        Guid id = Guid.NewGuid();

        await using LaboratoryDbContext db = CreateContext();

        db.Laboratories.Add(new LaboratoryRecord
        {
            Id = id,
            Title = "LAB-06 test",
            Status = "Draft",
            CreatedBy = Guid.NewGuid(),
            CreatedAt = DateTimeOffset.UtcNow
        });

        await db.SaveChangesAsync();

        _createdLabs.Add(id);

        return id;
    }

    private static async Task<int> CountEdgesAsync(
        Guid first,
        Guid second)
    {
        await using LaboratoryDbContext db = CreateContext();

        return await db.LabPrerequisites.CountAsync(x =>
            (x.LaboratoryId == first &&
             x.PrerequisiteLabId == second) ||

            (x.LaboratoryId == second &&
             x.PrerequisiteLabId == first));
    }
}

[TestFixture]
public class LabPrerequisiteStoreAdapterGuardTests
{
    [Test]
    public async Task NullStore_ReturnsStorageUnavailable()
    {
        var adapter = new LabPrerequisiteStoreAdapter(null);

        var laboratoryId = Guid.NewGuid();

        var prerequisite = LabPrerequisite.Create(
            laboratoryId, Guid.NewGuid()).Value!;

        var added = await adapter.AddAsync(prerequisite);
        var removed = await adapter.RemoveAsync(prerequisite);
        var read = await adapter.GetForLaboratoryAsync(laboratoryId);

        Assert.Multiple(() =>
        {
            Assert.That(added.IsSuccess, Is.False);
            Assert.That(added.Error,
                Is.EqualTo(PrerequisiteRepositoryError.StorageUnavailable));

            Assert.That(removed.IsSuccess, Is.False);
            Assert.That(removed.Error,
                Is.EqualTo(PrerequisiteRepositoryError.StorageUnavailable));

            Assert.That(read.IsSuccess, Is.False);
            Assert.That(read.Error,
                Is.EqualTo(PrerequisiteRepositoryError.StorageUnavailable));
        });
    }
}
