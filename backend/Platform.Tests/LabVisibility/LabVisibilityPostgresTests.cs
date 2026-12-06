using System.Data.Common;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Platform.LabVisibility.Domain;
using Platform.LabVisibility.Infrastructure.Persistence;

namespace Platform.Tests.LabVisibility;

// AUT-04 (Antonić, KT2-09): odvajanje ključa provereno nad pravom PostgreSQL bazom, ne samo nad InMemory.
// Baza je izolovana i pravi je scripts/test-labvisibility-postgres.ps1; bez promenljive testovi se preskaču.
[TestFixture]
[Category("Integration")]
[NonParallelizable]
public class LabVisibilityPostgresTests
{
    // Samo posebna TEST baza. Nikad ne usmeravati na deljenu ili produkcionu bazu.
    public const string ConnectionVariable = "LABVISIBILITY_TEST_POSTGRES";

    private const string SecretAnswer = "SECRET-ANSWER-42";
    private const string KeyTable = "lab_evaluator_key";

    private static readonly Guid CourseId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid TeacherId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private readonly List<Guid> createdLabs = [];

    private static string? ConnectionString => Environment.GetEnvironmentVariable(ConnectionVariable);

    [OneTimeSetUp]
    public async Task MigrateDatabase()
    {
        if (string.IsNullOrWhiteSpace(ConnectionString))
            Assert.Ignore($"{ConnectionVariable} nije podešen; testovi nad PostgreSQL-om su preskočeni.");

        await using var db = new PostgresDbFactory().CreateDbContext();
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
        await using var db = new PostgresDbFactory().CreateDbContext();
        await db.PublicContents.Where(x => ids.Contains(x.LabId)).ExecuteDeleteAsync();
    }

    // ---- Šema u pravoj bazi ----

    [Test]
    public async Task Database_AnswerColumnExistsOnlyInEvaluatorKeyTable()
    {
        await using var db = new PostgresDbFactory().CreateDbContext();

        var tables = await db.Database
            .SqlQueryRaw<string>(
                "SELECT table_name AS \"Value\" FROM information_schema.columns " +
                "WHERE table_schema = 'lab_visibility' AND column_name ILIKE '%answer%'")
            .ToListAsync();

        Assert.That(tables, Is.EqualTo(new[] { KeyTable }));
    }

    // ---- Javni reader ----

    [Test]
    public async Task Reader_ReadsLabFromPostgres_WithoutAnswer()
    {
        var dbFactory = new PostgresDbFactory();
        var content = PublishedLab();
        await SeedAsync(dbFactory, content, Answers());

        var read = await new EfLabPublicContentReader(dbFactory).GetAsync(content.LabId);

        Assert.That(read, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(read!.Title, Is.EqualTo(content.Title));
            Assert.That(read.Tasks.Select(t => t.TaskId), Is.EqualTo(new[] { "t1", "t2" }));
            Assert.That(read.Tasks.First().Options, Is.EqualTo(new[] { "A", "B" }), "text[] mora da se vrati ceo i u redu.");
            Assert.That(JsonSerializer.Serialize(read), Does.Not.Contain(SecretAnswer));
        });
    }

    [Test]
    public async Task ReaderSql_NeverTouchesEvaluatorKeyTable()
    {
        // NEGATIVNI TEST (KT2-09): hvata se svaki SQL koji javni reader pošalje bazi.
        var dbFactory = new PostgresDbFactory();
        var content = PublishedLab();
        await SeedAsync(dbFactory, content, Answers());
        dbFactory.Sql.Clear();

        var reader = new EfLabPublicContentReader(dbFactory);
        await reader.GetAsync(content.LabId);
        await reader.GetAsync(Guid.NewGuid());

        Assert.That(dbFactory.Sql, Is.Not.Empty, "Reader mora da pita bazu; inače test ništa ne dokazuje.");
        Assert.That(dbFactory.Sql.Where(sql => sql.Contains(KeyTable, StringComparison.OrdinalIgnoreCase)), Is.Empty);
    }

    [Test]
    public async Task KeyStoreSql_DoesTouchEvaluatorKeyTable()
    {
        // Kontrola: hvatanje SQL-a radi, pa prethodni test nije prošao slučajno.
        var dbFactory = new PostgresDbFactory();
        var content = PublishedLab();
        await SeedAsync(dbFactory, content, Answers());
        dbFactory.Sql.Clear();

        await new EfEvaluatorKeyStore(dbFactory).GetAsync(content.LabId);

        Assert.That(dbFactory.Sql.Any(sql => sql.Contains(KeyTable, StringComparison.OrdinalIgnoreCase)), Is.True);
    }

    // ---- Store i transakcija ----

    [Test]
    public async Task Store_SaveThenGet_RoundTripsKey()
    {
        var dbFactory = new PostgresDbFactory();
        var content = DraftLab();
        await SeedAsync(dbFactory, content, answers: null);
        var store = new EfEvaluatorKeyStore(dbFactory);

        var saved = await store.SaveAsync(EvaluatorKey.Create(content, Answers()).RequireSuccess());
        var key = await store.GetAsync(content.LabId);

        Assert.That(saved, Is.EqualTo(LabVisibilityResult.Ok));
        Assert.That(key, Is.Not.Null);
        Assert.That(
            key!.Answers.Select(a => (a.TaskId, a.ExpectedAnswer)),
            Is.EquivalentTo(new[] { ("t1", SecretAnswer), ("t2", "C") }));
    }

    [Test]
    public async Task Store_Save_ReplacesWholeKey()
    {
        var dbFactory = new PostgresDbFactory();
        var content = DraftLab();
        await SeedAsync(dbFactory, content, Answers());

        var saved = await new EfEvaluatorKeyStore(dbFactory).SaveAsync(
            EvaluatorKey.Create(content, [TaskAnswerKey.Create("t1", "NEW-1").RequireSuccess(), TaskAnswerKey.Create("t2", "NEW-2").RequireSuccess()]).RequireSuccess());

        await using var db = dbFactory.CreateDbContext();
        var rows = await db.EvaluatorKeys.Where(x => x.LabId == content.LabId).ToListAsync();

        Assert.That(saved, Is.EqualTo(LabVisibilityResult.Ok));
        Assert.That(rows.Select(r => r.ExpectedAnswer), Is.EquivalentTo(new[] { "NEW-1", "NEW-2" }));
    }

    [Test]
    public async Task Store_SaveForPublishedLab_ReturnsStateChangedAndKeepsOldKey()
    {
        // NEGATIVNI TEST (T27): skladište ponovo čita stanje pod lock-om. Laboratorija je u bazi već
        // Published (npr. objavljena posle provere u SaveEvaluatorKey), pa se ključ ne sme promeniti.
        var dbFactory = new PostgresDbFactory();
        var content = PublishedLab();
        await SeedAsync(dbFactory, content, Answers());

        var saved = await new EfEvaluatorKeyStore(dbFactory).SaveAsync(
            EvaluatorKey.Create(content, [TaskAnswerKey.Create("t1", "NEW-1").RequireSuccess(), TaskAnswerKey.Create("t2", "NEW-2").RequireSuccess()]).RequireSuccess());

        await using var db = dbFactory.CreateDbContext();
        var rows = await db.EvaluatorKeys.Where(x => x.LabId == content.LabId).ToListAsync();

        Assert.That(saved, Is.EqualTo(new LabVisibilityResult.Failure(LabVisibilityErrorCodes.StateChanged)));
        Assert.That(rows.Select(r => r.ExpectedAnswer), Is.EquivalentTo(new[] { SecretAnswer, "C" }));
        Assert.That(
            dbFactory.Sql.Any(sql => sql.Contains("FOR UPDATE", StringComparison.OrdinalIgnoreCase)), Is.True,
            "Stanje mora da se čita uz zaključavanje reda.");
    }

    [Test]
    public async Task Store_SaveForUnknownLab_ReturnsNotFoundAndWritesNothing()
    {
        var dbFactory = new PostgresDbFactory();
        var content = DraftLab(); // namerno nije upisana u bazu

        var saved = await new EfEvaluatorKeyStore(dbFactory).SaveAsync(EvaluatorKey.Create(content, Answers()).RequireSuccess());

        await using var db = dbFactory.CreateDbContext();
        Assert.That(saved, Is.EqualTo(new LabVisibilityResult.Failure(LabVisibilityErrorCodes.LabNotFound)));
        Assert.That(await db.EvaluatorKeys.AnyAsync(x => x.LabId == content.LabId), Is.False);
    }

    [Test]
    public async Task Store_FailedSave_ReturnsStorageUnavailable_RollsBackAndKeepsOldKey()
    {
        // NEGATIVNI TEST: brisanje starog ključa i upis novog su jedna transakcija.
        // Novi ključ pokazuje na zadatak koji ne postoji u bazi, pa upis pada na stranom ključu
        // posle brisanja; stari ključ mora da ostane ceo. ADR-004: greška baze je rezultat
        // storage.unavailable (API 503), a ne izuzetak koji bi došao do klijenta kao 500.
        var dbFactory = new PostgresDbFactory();
        var content = DraftLab();
        await SeedAsync(dbFactory, content, Answers());

        var notInDatabase = LabPublicContent.Create(
            content.LabId, CourseId, TeacherId, LabVisibilityState.Draft, "Druga verzija", "Cilj",
            [PublicTask.Create("t3", 1, "Zadatak koji nije u bazi?", ["X"]).RequireSuccess()]).RequireSuccess();
        var badKey = EvaluatorKey.Create(notInDatabase, [TaskAnswerKey.Create("t3", "X").RequireSuccess()]).RequireSuccess();

        var saved = await new EfEvaluatorKeyStore(dbFactory).SaveAsync(badKey);
        Assert.That(saved, Is.EqualTo(new LabVisibilityResult.Failure(LabVisibilityErrorCodes.StorageUnavailable)));

        var kept = await new EfEvaluatorKeyStore(dbFactory).GetAsync(content.LabId);
        Assert.That(kept, Is.Not.Null, "Rollback nije vratio obrisan ključ.");
        Assert.That(kept!.Answers.Select(a => a.ExpectedAnswer), Is.EquivalentTo(new[] { SecretAnswer, "C" }));
    }

    [Test]
    public async Task Store_IncompleteKeyInDatabase_IsRejected()
    {
        var dbFactory = new PostgresDbFactory();
        var content = PublishedLab();
        await SeedAsync(dbFactory, content, [TaskAnswerKey.Create("t1", SecretAnswer).RequireSuccess()]);

        // #323 (AUT-04-15): bez izuzetka; nepotpun ključ se ne vraća (null) i diže se alarm bez odgovora.
        var logger = new RecordingLogger<EfEvaluatorKeyStore>();
        var key = await new EfEvaluatorKeyStore(dbFactory, logger).GetAsync(content.LabId);

        Assert.That(key, Is.Null);
        Assert.That(logger.Entries.Single().EventId, Is.EqualTo(EfEvaluatorKeyStore.StoredKeyInvalid));
        Assert.That(logger.Entries.Single().Message, Does.Not.Contain(SecretAnswer));
    }

    // ---- Sadržaj i ključ zajedno ili ništa ----

    [Test]
    public async Task NewLab_ContentAndKeyAreSavedTogether()
    {
        var dbFactory = new PostgresDbFactory();
        var content = PublishedLab();

        await using (var db = dbFactory.CreateDbContext())
        {
            var added = LabVisibilityDemoSeed.AddLabWithKey(db, content, EvaluatorKey.Create(content, Answers()).RequireSuccess());
            Assert.That(added, Is.EqualTo(LabVisibilityResult.Ok));
            await db.SaveChangesAsync();
        }

        await using var check = dbFactory.CreateDbContext();
        Assert.That(await check.PublicContents.CountAsync(x => x.LabId == content.LabId), Is.EqualTo(1));
        Assert.That(await check.EvaluatorKeys.CountAsync(x => x.LabId == content.LabId), Is.EqualTo(2));
    }

    [Test]
    public async Task NewLab_KeyFails_NothingIsSaved()
    {
        // NEGATIVNI TEST: ključ pokazuje na zadatak koji sadržaj nema, pa upis ključa pada na stranom ključu;
        // isti SaveChanges nosi i sadržaj, pa u bazi ne sme da ostane laboratorija bez ključa.
        var dbFactory = new PostgresDbFactory();
        var content = PublishedLab();
        var otherVersion = LabPublicContent.Create(
            content.LabId, CourseId, TeacherId, LabVisibilityState.Draft, "Druga verzija", "Cilj",
            [PublicTask.Create("t3", 1, "Zadatak koji sadržaj nema?", ["X"]).RequireSuccess()]).RequireSuccess();
        var keyForOtherVersion = EvaluatorKey.Create(otherVersion, [TaskAnswerKey.Create("t3", "X").RequireSuccess()]).RequireSuccess();

        await using (var db = dbFactory.CreateDbContext())
        {
            LabVisibilityDemoSeed.AddLabWithKey(db, content, keyForOtherVersion);
            Assert.ThrowsAsync<DbUpdateException>(async () => await db.SaveChangesAsync());
        }

        await using var check = dbFactory.CreateDbContext();
        Assert.That(await check.PublicContents.AnyAsync(x => x.LabId == content.LabId), Is.False,
            "Sadržaj je upisan iako ključ nije: laboratorija bez ključa.");
        Assert.That(await check.EvaluatorKeys.AnyAsync(x => x.LabId == content.LabId), Is.False);
    }

    [Test]
    public async Task NewLab_KeyForOtherLab_ReturnsFailureAndAddsNothing()
    {
        // #323: ključ druge laboratorije je očekivana greška (rezultat, ne izuzetak) i ništa se ne dodaje u kontekst.
        var dbFactory = new PostgresDbFactory();
        var content = PublishedLab();
        var otherLab = DraftLab();

        await using var db = dbFactory.CreateDbContext();
        var added = LabVisibilityDemoSeed.AddLabWithKey(db, content, EvaluatorKey.Create(otherLab, Answers()).RequireSuccess());

        Assert.That(added, Is.EqualTo(new LabVisibilityResult.Failure(LabVisibilityErrorCodes.KeyLabMismatch)));
        Assert.That(db.ChangeTracker.Entries().Any(), Is.False);
    }

    // ---- Pomoćne metode ----

    private LabPublicContent PublishedLab() => Lab(LabVisibilityState.Published);

    // Ključ se menja samo dok je laboratorija Draft (T27), pa testovi upisa koriste nacrt.
    private LabPublicContent DraftLab() => Lab(LabVisibilityState.Draft);

    private LabPublicContent Lab(LabVisibilityState state)
    {
        var labId = Guid.NewGuid();
        createdLabs.Add(labId);

        return LabPublicContent.Create(
            labId, CourseId, TeacherId, state,
            "Analiza dnevnika", "Pronađi povezane događaje",
            [
                PublicTask.Create("t1", 1, "Koji događaj je prvi?", ["A", "B"]).RequireSuccess(),
                PublicTask.Create("t2", 2, "Koji je izvor?", ["C", "D"]).RequireSuccess()
            ]).RequireSuccess();
    }

    private static TaskAnswerKey[] Answers() =>
        [TaskAnswerKey.Create("t1", SecretAnswer).RequireSuccess(), TaskAnswerKey.Create("t2", "C").RequireSuccess()];

    // Upis direktno kroz redove, da i nepotpun ključ može da se postavi u bazu.
    private static async Task SeedAsync(
        IDbContextFactory<LabVisibilityDbContext> dbFactory,
        LabPublicContent content,
        TaskAnswerKey[]? answers)
    {
        await using var db = await dbFactory.CreateDbContextAsync();

        db.PublicContents.Add(new LabPublicContentRow
        {
            LabId = content.LabId,
            CourseId = content.CourseId,
            AuthorId = content.AuthorId,
            State = content.State.ToString(),
            Title = content.Title,
            Goal = content.Goal,
            Tasks = content.Tasks
                .Select(t => new LabPublicTaskRow
                {
                    LabId = content.LabId,
                    TaskId = t.TaskId,
                    Order = t.Order,
                    Prompt = t.Prompt,
                    Options = t.Options.ToList()
                })
                .ToList()
        });

        foreach (var answer in answers ?? Array.Empty<TaskAnswerKey>())
        {
            db.EvaluatorKeys.Add(new EvaluatorKeyRow
            {
                LabId = content.LabId,
                TaskId = answer.TaskId,
                ExpectedAnswer = answer.ExpectedAnswer
            });
        }

        await db.SaveChangesAsync();
    }

    // Svaki poziv pravi nov DbContext nad test bazom, kao AddDbContextFactory u aplikaciji,
    // i pamti tekst svakog SQL-a koji ode u bazu.
    private sealed class PostgresDbFactory : IDbContextFactory<LabVisibilityDbContext>
    {
        private readonly SqlCapture capture = new();

        public List<string> Sql => capture.Commands;

        public LabVisibilityDbContext CreateDbContext() =>
            new(new DbContextOptionsBuilder<LabVisibilityDbContext>()
                .UseNpgsql(
                    ConnectionString,
                    npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", LabVisibilityDbContext.Schema))
                .AddInterceptors(capture)
                .Options);
    }

    private sealed class SqlCapture : DbCommandInterceptor
    {
        public List<string> Commands { get; } = [];

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Commands.Add(command.CommandText);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Commands.Add(command.CommandText);
            return ValueTask.FromResult(result);
        }

        public override InterceptionResult<object> ScalarExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<object> result)
        {
            Commands.Add(command.CommandText);
            return result;
        }

        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<object> result,
            CancellationToken cancellationToken = default)
        {
            Commands.Add(command.CommandText);
            return ValueTask.FromResult(result);
        }

        public override InterceptionResult<int> NonQueryExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
        {
            Commands.Add(command.CommandText);
            return result;
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            Commands.Add(command.CommandText);
            return ValueTask.FromResult(result);
        }
    }
}
