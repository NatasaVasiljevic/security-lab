
using Microsoft.Extensions.Logging;
using Platform.Api.Modules.Laboratories.Application;
using Platform.Api.Modules.Laboratories.Domain;
using Platform.Api.Modules.Laboratories.Infrastructure;
using Platform.LaboratoryPersistence.Application;

namespace Laboratories.Tests;

[TestFixture]
public sealed class PostgresLaboratoryRepositoryMappingTests
{
    private static StoredLaboratory ValidRow() => new(
        Guid.NewGuid(), "Private laboratory title", "Draft", Guid.NewGuid(),
        new DateTimeOffset(2026, 12, 3, 12, 0, 0, TimeSpan.Zero), Guid.NewGuid());

    [TestCase("status", LaboratoryError.InvalidStatus)]
    [TestCase("numeric-status", LaboratoryError.InvalidStatus)]
    [TestCase("title", LaboratoryError.EmptyTitle)]
    [TestCase("long-title", LaboratoryError.TitleTooLong)]
    [TestCase("creator", LaboratoryError.EmptyCreatorId)]
    [TestCase("time", LaboratoryError.MissingCreationTime)]
    [TestCase("id", LaboratoryError.EmptyId)]
    public async Task InvalidRow_IsRejectedWithControlledDiagnostic(
        string scenario, LaboratoryError reason)
    {
        StoredLaboratory valid = ValidRow();
        StoredLaboratory row = scenario switch
        {
            "status" => valid with { Status = "private-invalid-status" },
            "numeric-status" => valid with { Status = "99" },
            "title" => valid with { Title = "   " },
            "long-title" => valid with { Title = new string('x', 201) },
            "creator" => valid with { CreatedBy = Guid.Empty },
            "time" => valid with { CreatedAt = default },
            _ => valid with { Id = Guid.Empty }
        };

        var logger = new RecordingLogger();
        var repository = new PostgresLaboratoryRepository(
            new Store(row), logger);

        Assert.That(await repository.GetByIdAsync(row.Id), Is.Null);

        var diagnostic = logger.Entries.Single();

        Assert.That(diagnostic.Level, Is.EqualTo(LogLevel.Error));
        Assert.That(diagnostic.Fields.Keys,
            Is.EquivalentTo(new[]
            {
                "LaboratoryId", "Reason", "{OriginalFormat}"
            }));

        Assert.That(diagnostic.Fields["LaboratoryId"], Is.EqualTo(row.Id));
        Assert.That(diagnostic.Fields["Reason"], Is.EqualTo(reason));
        Assert.That(diagnostic.Message, Does.Not.Contain(valid.Title));
        Assert.That(diagnostic.Message,
            Does.Not.Contain("private-invalid-status"));
        Assert.That(diagnostic.Message,
            Does.Not.Contain(valid.CreatedBy.ToString()));
    }

    [Test]
    public async Task ValidAndMissingRows_KeepTheExistingContractWithoutErrors()
    {
        StoredLaboratory row = ValidRow();
        var logger = new RecordingLogger();
        var repository = new PostgresLaboratoryRepository(
            new Store(row), logger);

        Laboratory? restored = await repository.GetByIdAsync(row.Id);

        Assert.That(restored, Is.Not.Null);

        Assert.That(
            (
                restored!.Id,
                restored.CourseId,
                restored.Title,
                restored.CreatedBy,
                restored.CreatedAt
            ),
            Is.EqualTo(
                (
                    row.Id,
                    row.CourseId!.Value,
                    row.Title,
                    row.CreatedBy,
                    row.CreatedAt
                )
            )
        );

        Assert.That(await repository.GetByIdAsync(Guid.NewGuid()), Is.Null);
        Assert.That(logger.Entries, Is.Empty);
    }

    [Test]
    public async Task List_ReportsInvalidRowAndReturnsOnlyValidLaboratories()
    {
        StoredLaboratory valid = ValidRow();
        StoredLaboratory invalid =
            ValidRow() with { Title = string.Empty };

        var logger = new RecordingLogger();
        var repository = new PostgresLaboratoryRepository(
            new Store(valid, invalid), logger);

        var rows = await repository.ListAsync();

        Assert.That(
            rows.Select(row => row.Id),
            Is.EqualTo(new[] { valid.Id }));

        Assert.That(logger.Entries, Has.Count.EqualTo(1));

        Assert.That(
            logger.Entries.Single().Fields["LaboratoryId"],
            Is.EqualTo(invalid.Id));
    }

    [Test]
    public async Task AddRevision_WhenRetriesExhausted_ReturnsUnavailable()
    {
        var store = new Store
        {
            RevisionResult = RevisionWriteResult.Conflict
        };

        var repository = new PostgresLaboratoryRepository(store);

        RepositoryResult<LabRevision> result =
            await repository.AddRevisionAsync(Guid.NewGuid());

        Assert.Multiple(() =>
        {
            Assert.That(
                result.Status,
                Is.EqualTo(RepositoryStatus.Unavailable));

            Assert.That(result.IsSuccess, Is.False);
            Assert.That(result.Value, Is.Null);
        });
    }

    private sealed class Store(params StoredLaboratory[] rows)
        : ILaboratoryStore
    {
        public RevisionWriteResult RevisionResult { get; set; } =
            RevisionWriteResult.NotFound;

        public Task<StoredLaboratory?> GetByIdAsync(
            Guid id,
            CancellationToken ct = default) =>
            Task.FromResult(
                rows.FirstOrDefault(row => row.Id == id));

        public Task<IReadOnlyList<StoredLaboratory>> ListAsync(
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<StoredLaboratory>>(rows);

        public Task AddAsync(
            StoredLaboratory laboratory,
            CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task<bool> UpdateAsync(
            StoredLaboratory laboratory,
            CancellationToken ct = default) =>
            Task.FromResult(false);

        public Task<RevisionWriteResult> AddRevisionAsync(
            Guid laboratoryId,
            CancellationToken ct = default) =>
            Task.FromResult(RevisionResult);

        public Task<IReadOnlyList<StoredRevision>?> GetRevisionsAsync(
            Guid laboratoryId,
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<StoredRevision>?>(null);
    }

    private sealed class RecordingLogger
        : ILogger<PostgresLaboratoryRepository>
    {
        public List<(
            LogLevel Level,
            string Message,
            Dictionary<string, object?> Fields)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            var fields =
                ((IEnumerable<KeyValuePair<string, object?>>)state!)
                .ToDictionary(pair => pair.Key, pair => pair.Value);

            Entries.Add((
                logLevel,
                formatter(state, exception),
                fields
            ));
        }
    }
}
