using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Platform.LabVisibility.Contracts;
using Platform.LabVisibility.Domain;

namespace Platform.LabVisibility.Infrastructure.Persistence;

// Izmišljeni demo podaci za lokalni razvoj i KT1 demo. Isti ID-jevi kao u frontend mock-u (Ferjuc).
public static class LabVisibilityDemoSeed
{
    public static readonly Guid DemoCourseId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    public static readonly Guid TeacherId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    public static readonly Guid PublishedLabId = Guid.Parse("44444444-4444-4444-4444-444444444444");
    public static readonly Guid DraftLabId = Guid.Parse("55555555-5555-5555-5555-555555555555");

    // Demo laboratorija sa ključem. Positional record, pa radi i `foreach (var (content, key) in Create())`.
    public sealed record DemoLab(LabPublicContent Content, EvaluatorKey Key);

    // Prolazi kroz domensku validaciju kao i svaki drugi sadržaj. Vraća samo ispravne demo laboratorije
    // (koriste ga testovi i InMemory host); neispravnu SeedLabVisibilityDemoAsync preskače uz upozorenje.
    public static IReadOnlyList<DemoLab> Create() =>
        CreateDemoLabs()
            .Select(demo => demo.Result)
            .OfType<LabVisibilityResult<DemoLab>.Success>()
            .Select(valid => valid.Value)
            .ToList();

    // #323 (AUT-04-15): svaka demo laboratorija je zaseban rezultat, bez izuzetka. Greška u jednoj
    // ne sprečava ostale, a ID laboratorije ostaje uz rezultat da bi upozorenje reklo koja je preskočena.
    private static IReadOnlyList<DemoLabResult> CreateDemoLabs() =>
    [
        new(PublishedLabId, DemoLabFrom(
            PublishedLabId,
            LabVisibilityState.Published,
            "Analiza sumnjivih prijava",
            "Prepoznaj napad pogađanja lozinke u dnevniku prijava.",
            [
                PublicTask.Create("t1", 1, "Posle koliko neuspešnih pokušaja je nalog student@example.com zaključan?", ["3", "5", "10"]),
                PublicTask.Create("t2", 2, "Koja mera najviše usporava napad pogađanja lozinke?", ["Ograničenje broja pokušaja", "Duža sesija", "Duža lozinka za administratora"])
            ],
            [
                TaskAnswerKey.Create("t1", "5"),
                TaskAnswerKey.Create("t2", "Ograničenje broja pokušaja")
            ])),
        new(DraftLabId, DemoLabFrom(
            DraftLabId,
            LabVisibilityState.Draft,
            "Provera integriteta preuzetog fajla",
            "Uporedi heš preuzetog fajla sa objavljenom vrednošću.",
            [
                PublicTask.Create("t1", 1, "Koji algoritam je pogodan za proveru integriteta?", ["MD5", "SHA-256", "Base64"])
            ],
            [
                TaskAnswerKey.Create("t1", "SHA-256")
            ]))
    ];

    private static LabVisibilityResult<DemoLab> DemoLabFrom(
        Guid labId,
        LabVisibilityState state,
        string title,
        string goal,
        IEnumerable<LabVisibilityResult<PublicTask>> tasks,
        IEnumerable<LabVisibilityResult<TaskAnswerKey>> answers) =>
        LabVisibilityResults.Collect(tasks)
            .Bind(validTasks => LabPublicContent.Create(labId, DemoCourseId, TeacherId, state, title, goal, validTasks))
            .Bind(content => LabVisibilityResults.Collect(answers)
                .Bind(validAnswers => EvaluatorKey.Create(content, validAnswers))
                .Map(key => new DemoLab(content, key)));

    private sealed record DemoLabResult(Guid LabId, LabVisibilityResult<DemoLab> Result);

    // Dodaje sadržaj i ključ nove laboratorije u ISTI DbContext. Upis se dešava tek na SaveChanges,
    // koji EF radi u jednoj transakciji (i sam poređa INSERT-e po stranim ključevima): ako ključ
    // ne može da se upiše, ne upisuje se ni sadržaj, pa laboratorija nikad ne ostane bez ključa.
    // #323: ključ za drugu laboratoriju je očekivana greška, pa se vraća kao rezultat i ništa se ne dodaje.
    public static LabVisibilityResult AddLabWithKey(LabVisibilityDbContext db, LabPublicContent content, EvaluatorKey key)
    {
        if (key.LabId != content.LabId)
            return new LabVisibilityResult.Failure(LabVisibilityErrorCodes.KeyLabMismatch);

        db.PublicContents.Add(LabVisibilityMapping.ToRow(content));
        db.EvaluatorKeys.AddRange(LabVisibilityMapping.ToRows(key));
        return LabVisibilityResult.Ok;
    }

    // Poziva se samo u Development okruženju (Program.cs). Pravi demo laboratorije kroz domensku
    // validaciju, a upis prepušta ILabVisibilityDemoSeeder-u koji odgovara registrovanom skladištu
    // (PostgreSQL ili memorija); izbor implementacije je u AddLabVisibility.
    public static async Task SeedLabVisibilityDemoAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(LabVisibilityDemoSeed));
        var labs = new List<DemoLab>();
        foreach (var demo in CreateDemoLabs())
        {
            if (demo.Result is LabVisibilityResult<DemoLab>.Success valid)
                labs.Add(valid.Value);
            else if (demo.Result is LabVisibilityResult<DemoLab>.Failure invalid)
                logger.LogWarning("LabVisibility: demo laboratorija {LabId} nije ispravna ({Code}) i preskače se.", demo.LabId, invalid.Code);
        }

        await services.GetRequiredService<ILabVisibilityDemoSeeder>().SeedAsync(labs, cancellationToken);
    }
}
