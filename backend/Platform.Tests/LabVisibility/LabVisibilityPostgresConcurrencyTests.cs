using Microsoft.EntityFrameworkCore;
using Platform.LabVisibility.Domain;
using Platform.LabVisibility.Infrastructure.Persistence;

namespace Platform.Tests.LabVisibility;

// T27 (AUT-07, Cvetojević): objava i upis evaluator ključa u isto vreme, nad pravim PostgreSQL-om.
// EfEvaluatorKeyStore.SaveAsync zaključava red laboratorije (SELECT ... FOR UPDATE) i tek tada proverava Draft;
// objava (EfLabPublicationStateStore) menja isti red uslovnim UPDATE ... WHERE state = 'Draft'.
// Prva dva testa drže jednu stranu otvorenu u transakciji i proveravaju da druga čeka, pa posle vidi novo stanje.
// Treći pušta obe operacije zaista u isto vreme i proverava da je ishod uvek dosledan.
// Baza je ista kao za LabVisibilityPostgresTests (scripts/test-labvisibility-postgres.ps1); bez promenljive se preskače.
[TestFixture]
[Category("Integration")]
[NonParallelizable]
public class LabVisibilityPostgresConcurrencyTests
{
    private static readonly Guid CourseId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid TeacherId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    // Koliko dugo druga operacija mora da stoji dok prva drži red, i najduže čekanje na kraj.
    private static readonly TimeSpan BlockedFor = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(15);

    private static readonly string[] OldAnswers = ["OLD-1", "OLD-2"];
    private static readonly string[] NewAnswers = ["NEW-1", "NEW-2"];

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
    public async Task Publication_WaitsForKeyWrite_ThenPublishes()
    {
        // Upis ključa je u toku: drži isti lock reda kao EfEvaluatorKeyStore.SaveAsync.
        var content = await SeedDraftAsync();
        await using var writer = Open();
        await using var tx = await writer.Database.BeginTransactionAsync();
        await LockLabRowAsync(writer, content.LabId);

        var publish = new EfLabPublicationStateStore(new Factory())
            .TryChangeStateAsync(content.LabId, LabVisibilityState.Draft, LabVisibilityState.Published)
            .AsTask();

        await Task.Delay(BlockedFor);
        Assert.That(publish.IsCompleted, Is.False, "Objava mora da čeka dok upis ključa drži red laboratorije.");

        await tx.CommitAsync();

        Assert.That(await publish.WaitAsync(MaxWait), Is.True, "Posle upisa ključa laboratorija je i dalje Draft, pa se objavljuje.");
        Assert.That(await StateAsync(content.LabId), Is.EqualTo(nameof(LabVisibilityState.Published)));
    }

    [Test]
    public async Task KeyWrite_WaitsForPublication_ThenRefusesAndKeepsKeyThatPublicationSaw()
    {
        // NEGATIVNI TEST (T27): objava je u toku (UPDATE još nije potvrđen). Upis ključa čeka na red,
        // posle potvrde objave vidi Published i odbija; ključ ostaje onaj koji je objava videla.
        var content = await SeedDraftAsync();
        await using var publisher = Open();
        await using var tx = await publisher.Database.BeginTransactionAsync();
        var changed = await publisher.PublicContents
            .Where(x => x.LabId == content.LabId && x.State == nameof(LabVisibilityState.Draft))
            .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.State, nameof(LabVisibilityState.Published)));
        Assert.That(changed, Is.EqualTo(1));

        var save = new EfEvaluatorKeyStore(new Factory()).SaveAsync(NewKey(content)).AsTask();

        await Task.Delay(BlockedFor);
        Assert.That(save.IsCompleted, Is.False, "Upis ključa mora da čeka dok objava drži red laboratorije.");

        await tx.CommitAsync();

        Assert.That(
            await save.WaitAsync(MaxWait),
            Is.EqualTo(new LabVisibilityResult.Failure(LabVisibilityErrorCodes.StateChanged)));
        Assert.That(await AnswersAsync(content.LabId), Is.EquivalentTo(OldAnswers));
    }

    [Test]
    public async Task SimultaneousPublicationAndKeyWrite_AlwaysEndConsistent([Range(1, 10)] int attempt)
    {
        // Obe operacije kreću u istom trenutku. Ko god dobije red prvi, kraj mora biti jedan od dva ispravna:
        //   upis je bio pre objave → Ok i novi ključ;  objava je bila pre upisa → StateChanged i stari ključ.
        // Objava uvek uspeva, jer upis ključa ne menja stanje. Nema izuzetka ni zaglavljivanja.
        var content = await SeedDraftAsync();
        var factory = new Factory();
        var go = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var save = Task.Run(async () =>
        {
            await go.Task;
            return await new EfEvaluatorKeyStore(factory).SaveAsync(NewKey(content));
        });
        var publish = Task.Run(async () =>
        {
            await go.Task;
            return await new EfLabPublicationStateStore(factory)
                .TryChangeStateAsync(content.LabId, LabVisibilityState.Draft, LabVisibilityState.Published);
        });

        go.SetResult();
        await Task.WhenAll(save, publish).WaitAsync(MaxWait);

        var answers = await AnswersAsync(content.LabId);
        var state = await StateAsync(content.LabId);
        Assert.Multiple(() =>
        {
            Assert.That(publish.Result, Is.True, $"Pokušaj {attempt}: objava mora da prođe.");
            Assert.That(state, Is.EqualTo(nameof(LabVisibilityState.Published)));

            if (save.Result.IsSuccess)
            {
                Assert.That(answers, Is.EquivalentTo(NewAnswers), $"Pokušaj {attempt}: upis je prošao, pa mora biti novi ključ.");
            }
            else
            {
                Assert.That(save.Result, Is.EqualTo(new LabVisibilityResult.Failure(LabVisibilityErrorCodes.StateChanged)));
                Assert.That(answers, Is.EquivalentTo(OldAnswers), $"Pokušaj {attempt}: upis je odbijen, pa ključ ostaje stari.");
            }
        });
    }

    // ---- Pomoćne metode ----

    private async Task<LabPublicContent> SeedDraftAsync()
    {
        var labId = Guid.NewGuid();
        createdLabs.Add(labId);

        var content = LabPublicContent.Create(
            labId, CourseId, TeacherId, LabVisibilityState.Draft,
            "Analiza dnevnika", "Pronađi povezane događaje",
            [
                PublicTask.Create("t1", 1, "Koji događaj je prvi?", ["A", "B"]).RequireSuccess(),
                PublicTask.Create("t2", 2, "Koji je izvor?", ["C", "D"]).RequireSuccess()
            ]).RequireSuccess();

        await using var db = Open();
        var added = LabVisibilityDemoSeed.AddLabWithKey(db, content, Key(content, OldAnswers));
        Assert.That(added, Is.EqualTo(LabVisibilityResult.Ok));
        await db.SaveChangesAsync();

        return content;
    }

    private static EvaluatorKey NewKey(LabPublicContent content) => Key(content, NewAnswers);

    private static EvaluatorKey Key(LabPublicContent content, string[] answers) =>
        EvaluatorKey.Create(
            content,
            [
                TaskAnswerKey.Create("t1", answers[0]).RequireSuccess(),
                TaskAnswerKey.Create("t2", answers[1]).RequireSuccess()
            ]).RequireSuccess();

    // Isti upit kao u EfEvaluatorKeyStore.SaveAsync.
    private static Task<List<string>> LockLabRowAsync(LabVisibilityDbContext db, Guid labId) =>
        db.Database
            .SqlQuery<string>($"""SELECT state AS "Value" FROM lab_visibility.lab_public_content WHERE lab_id = {labId} FOR UPDATE""")
            .ToListAsync();

    private static async Task<string> StateAsync(Guid labId)
    {
        await using var db = Open();
        return await db.PublicContents.Where(x => x.LabId == labId).Select(x => x.State).SingleAsync();
    }

    private static async Task<List<string>> AnswersAsync(Guid labId)
    {
        await using var db = Open();
        return await db.EvaluatorKeys.Where(x => x.LabId == labId).Select(x => x.ExpectedAnswer).ToListAsync();
    }

    private static LabVisibilityDbContext Open() =>
        new(new DbContextOptionsBuilder<LabVisibilityDbContext>()
            .UseNpgsql(
                ConnectionString,
                npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", LabVisibilityDbContext.Schema))
            .Options);

    // Svaka operacija dobija svoj DbContext, kao AddDbContextFactory u aplikaciji.
    private sealed class Factory : IDbContextFactory<LabVisibilityDbContext>
    {
        public LabVisibilityDbContext CreateDbContext() => Open();
    }
}
