using Microsoft.EntityFrameworkCore;
using Platform.LabVisibility.Application.Publication;
using Platform.LabVisibility.Contracts;
using Platform.LabVisibility.Domain;
using Platform.LabVisibility.Infrastructure.Persistence;
using Platform.LabVisibility.Infrastructure.Publication;

namespace Platform.Tests.LabVisibility;

// B03 (bezbednosni pregled, Cvetojević): objava traži ključ koji se zaista može koristiti, ne samo red u tabeli.
// Kroz aplikaciju (PUT) prazan ili predug odgovor ne može da nastane, pa se ovde oštećenje pravi direktno u bazi,
// kao kod ručnog uvoza ili kvara. Ime klase počinje sa LabVisibilityPostgres, pa je pokreće CI skripta
// scripts/test-labvisibility-postgres.ps1; bez promenljive okruženja se preskače.
[TestFixture]
[Category("Integration")]
[NonParallelizable]
public class LabVisibilityPostgresCoverageTests
{
    private static readonly Guid CourseId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid TeacherId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private readonly List<Guid> createdLabs = [];

    private static string? ConnectionString =>
        Environment.GetEnvironmentVariable(LabVisibilityPostgresTests.ConnectionVariable);

    [OneTimeSetUp]
    public async Task MigrateDatabase()
    {
        if (string.IsNullOrWhiteSpace(ConnectionString))
            Assert.Ignore($"{LabVisibilityPostgresTests.ConnectionVariable} nije podešen; testovi nad PostgreSQL-om su preskočeni.");

        await using var db = Open();
        await db.Database.MigrateAsync();
    }

    [TearDown]
    public async Task DeleteTestLabs()
    {
        if (createdLabs.Count == 0)
            return;

        var ids = createdLabs.ToArray();
        createdLabs.Clear();

        // Kaskada briše i zadatke i ključ.
        await using var db = Open();
        await db.PublicContents.Where(x => ids.Contains(x.LabId)).ExecuteDeleteAsync();
    }

    [Test]
    public async Task Coverage_CountsOnlyRowsWithUsableAnswer()
    {
        var content = await SeedDraftWithKeyAsync();
        await CorruptAnswerAsync(content.LabId, "t2", "");
        await CorruptAnswerAsync(content.LabId, "t3", new string('x', TaskAnswerKey.MaxExpectedAnswerLength + 1));
        await CorruptAnswerAsync(content.LabId, "t4", " \t\n ");

        var covered = await new EfEvaluatorKeyCoverage(new Factory()).GetCoveredTaskIdsAsync(content.LabId);

        Assert.That(covered, Is.EquivalentTo(new[] { "t1" }));
    }

    [Test]
    public async Task Coverage_AnswerOfExactlyMaxLength_StillCounts()
    {
        var content = await SeedDraftWithKeyAsync();
        await CorruptAnswerAsync(content.LabId, "t2", new string('x', TaskAnswerKey.MaxExpectedAnswerLength));

        var covered = await new EfEvaluatorKeyCoverage(new Factory()).GetCoveredTaskIdsAsync(content.LabId);

        Assert.That(covered, Is.EquivalentTo(new[] { "t1", "t2", "t3", "t4" }));
    }

    // NEGATIVNI TEST (B03): red postoji za svaki zadatak, ali jedan odgovor je prazan.
    // Objava mora biti odbijena (key_incomplete), laboratorija ostaje Draft, a pokušaj ide u audit.
    [Test]
    public async Task Publication_WithEmptyAnswerInDatabase_IsRejected_AndStaysDraft()
    {
        var content = await SeedDraftWithKeyAsync();
        await CorruptAnswerAsync(content.LabId, "t3", "");
        var audit = new RecordingAudit();

        var result = await Publication(content.LabId, audit).ExecuteAsync(content.LabId, null, "b03-reject");

        var state = await StateAsync(content.LabId);
        Assert.Multiple(() =>
        {
            Assert.That(result.Outcome, Is.EqualTo(LabPublicationOutcome.Rejected));
            Assert.That(result.ReasonCode, Is.EqualTo(ApplyLabPublication.KeyIncomplete));
            Assert.That(state, Is.EqualTo(nameof(LabVisibilityState.Draft)));
            Assert.That(audit.Events.Single().Outcome, Is.EqualTo(ApplyLabPublication.KeyIncomplete));
        });
    }

    // Kontrola: ispravan ključ i dalje omogućava objavu (popravka ne sme da blokira normalan tok).
    [Test]
    public async Task Publication_WithValidKeyInDatabase_IsPublished()
    {
        var content = await SeedDraftWithKeyAsync();

        var result = await Publication(content.LabId, new RecordingAudit()).ExecuteAsync(content.LabId, null, "b03-ok");

        Assert.That(result.Outcome, Is.EqualTo(LabPublicationOutcome.Published));
        Assert.That(await StateAsync(content.LabId), Is.EqualTo(nameof(LabVisibilityState.Published)));
    }

    // ---- Pomoćne metode ----

    private static ApplyLabPublication Publication(Guid labId, ILabVisibilityAudit audit)
    {
        var factory = new Factory();
        var source = new StubLabPublicationSource();
        source.Set(new LabPublication(labId, Guid.NewGuid(), LabPublicationStatus.Published, DateTimeOffset.UtcNow));

        return new ApplyLabPublication(
            source,
            new EfLabPublicContentReader(factory),
            new EfEvaluatorKeyCoverage(factory),
            new EfLabPublicationStateStore(factory),
            audit);
    }

    private async Task<LabPublicContent> SeedDraftWithKeyAsync()
    {
        var labId = Guid.NewGuid();
        createdLabs.Add(labId);

        var content = LabPublicContent.Create(
            labId, CourseId, TeacherId, LabVisibilityState.Draft,
            "Analiza dnevnika", "Pronađi povezane događaje",
            [
                PublicTask.Create("t1", 1, "Prvo pitanje", ["A", "B"]).RequireSuccess(),
                PublicTask.Create("t2", 2, "Drugo pitanje", ["C", "D"]).RequireSuccess(),
                PublicTask.Create("t3", 3, "Treće pitanje", ["E", "F"]).RequireSuccess(),
                PublicTask.Create("t4", 4, "Četvrto pitanje", ["G", "H"]).RequireSuccess()
            ]).RequireSuccess();

        var key = EvaluatorKey.Create(
            content,
            [
                TaskAnswerKey.Create("t1", "A").RequireSuccess(),
                TaskAnswerKey.Create("t2", "D").RequireSuccess(),
                TaskAnswerKey.Create("t3", "E").RequireSuccess(),
                TaskAnswerKey.Create("t4", "H").RequireSuccess()
            ]).RequireSuccess();

        await using var db = Open();
        Assert.That(LabVisibilityDemoSeed.AddLabWithKey(db, content, key), Is.EqualTo(LabVisibilityResult.Ok));
        await db.SaveChangesAsync();

        return content;
    }

    // Simulira oštećen ili ručno uvezen red: zaobilazi domensku validaciju i piše direktno u tabelu.
    private static async Task CorruptAnswerAsync(Guid labId, string taskId, string answer)
    {
        await using var db = Open();
        var changed = await db.EvaluatorKeys
            .Where(x => x.LabId == labId && x.TaskId == taskId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.ExpectedAnswer, answer));
        Assert.That(changed, Is.EqualTo(1));
    }

    private static async Task<string> StateAsync(Guid labId)
    {
        await using var db = Open();
        return await db.PublicContents.Where(x => x.LabId == labId).Select(x => x.State).SingleAsync();
    }

    private static LabVisibilityDbContext Open() =>
        new(new DbContextOptionsBuilder<LabVisibilityDbContext>()
            .UseNpgsql(
                ConnectionString,
                npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", LabVisibilityDbContext.Schema))
            .Options);

    private sealed class Factory : IDbContextFactory<LabVisibilityDbContext>
    {
        public LabVisibilityDbContext CreateDbContext() => Open();
    }

    private sealed class RecordingAudit : ILabVisibilityAudit
    {
        public List<LabVisibilityAuditEvent> Events { get; } = [];

        public ValueTask WriteAsync(LabVisibilityAuditEvent auditEvent, CancellationToken cancellationToken = default)
        {
            Events.Add(auditEvent);
            return ValueTask.CompletedTask;
        }
    }
}
