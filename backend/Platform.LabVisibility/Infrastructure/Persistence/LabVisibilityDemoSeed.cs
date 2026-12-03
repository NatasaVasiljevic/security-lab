using System.Data.Common;
using Microsoft.EntityFrameworkCore;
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

    // Prolazi kroz domensku validaciju kao i svaki drugi sadržaj.
    public static IReadOnlyList<(LabPublicContent Content, EvaluatorKey Key)> Create()
    {
        static T RequireValidSeed<T>(LabVisibilityResult<T> result) =>
            result.Match<T>(
                value => value,
                code => throw new InvalidOperationException($"Neispravni demo podaci laboratorije: {code}"));

        var published = RequireValidSeed(LabPublicContent.Create(
            PublishedLabId,
            DemoCourseId,
            TeacherId,
            LabVisibilityState.Published,
            "Analiza sumnjivih prijava",
            "Prepoznaj napad pogađanja lozinke u dnevniku prijava.",
            [
                RequireValidSeed(PublicTask.Create("t1", 1, "Posle koliko neuspešnih pokušaja je nalog student@example.com zaključan?", ["3", "5", "10"])),
                RequireValidSeed(PublicTask.Create("t2", 2, "Koja mera najviše usporava napad pogađanja lozinke?", ["Ograničenje broja pokušaja", "Duža sesija", "Duža lozinka za administratora"]))
            ]));

        var draft = RequireValidSeed(LabPublicContent.Create(
            DraftLabId,
            DemoCourseId,
            TeacherId,
            LabVisibilityState.Draft,
            "Provera integriteta preuzetog fajla",
            "Uporedi heš preuzetog fajla sa objavljenom vrednošću.",
            [
                RequireValidSeed(PublicTask.Create("t1", 1, "Koji algoritam je pogodan za proveru integriteta?", ["MD5", "SHA-256", "Base64"]))
            ]));

        var publishedKey = RequireValidSeed(EvaluatorKey.Create(published,
        [
            RequireValidSeed(TaskAnswerKey.Create("t1", "5")),
            RequireValidSeed(TaskAnswerKey.Create("t2", "Ograničenje broja pokušaja"))
        ]));

        var draftKey = RequireValidSeed(EvaluatorKey.Create(draft,
        [
            RequireValidSeed(TaskAnswerKey.Create("t1", "SHA-256"))
        ]));

        return [(published, publishedKey), (draft, draftKey)];
    }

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

    // Poziva se samo u Development okruženju (Program.cs). Demo podaci idu tamo odakle aplikacija zaista
    // čita: sa EF skladištem primeni migracije i upiše ih u PostgreSQL, a sa InMemory skladištem u memoriju.
    // Odluka je po registrovanom skladištu, ne po connection string-u, jer testni host (LabPreviewHostFactory)
    // vraća InMemory i kad lokalni user-secrets ili .env ima ConnectionStrings:LabVisibility.
    public static async Task SeedLabVisibilityDemoAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(LabVisibilityDemoSeed));
        var labs = Create();
        var keys = services.GetRequiredService<IEvaluatorKeyStore>();

        if (keys is InMemoryEvaluatorKeyStore)
        {
            var reader = services.GetRequiredService<InMemoryLabPublicContentReader>();
            foreach (var (content, key) in labs)
            {
                reader.Save(content);
                var saved = await keys.SaveAsync(key, cancellationToken);
                if (!saved.IsSuccess)
                    logger.LogWarning("LabVisibility: demo ključ za {LabId} nije upisan u memoriju.", content.LabId);
            }

            logger.LogInformation("LabVisibility: nema ConnectionStrings:LabVisibility, demo laboratorije su u memoriji.");
            return;
        }

        try
        {
            var dbFactory = services.GetRequiredService<IDbContextFactory<LabVisibilityDbContext>>();
            await using (var db = await dbFactory.CreateDbContextAsync(cancellationToken))
            {
                await db.Database.MigrateAsync(cancellationToken);

                foreach (var (content, key) in labs)
                {
                    if (await db.PublicContents.AnyAsync(x => x.LabId == content.LabId, cancellationToken))
                        continue;

                    var added = AddLabWithKey(db, content, key);
                    if (!added.IsSuccess)
                    {
                        // Ništa se ne čuva: SaveChanges ispod se ne poziva, pa ni ranije dodate laboratorije.
                        logger.LogWarning("LabVisibility: demo laboratorija {LabId} nije ispravna, demo podaci nisu upisani.", content.LabId);
                        return;
                    }
                }

                // Jedan SaveChanges = jedna transakcija: sadržaj i ključ se upišu zajedno ili ništa.
                await db.SaveChangesAsync(cancellationToken);
            }

            logger.LogInformation("LabVisibility: migracije primenjene, demo laboratorije upisane u PostgreSQL.");
        }
        catch (Exception ex) when (ex is DbException or DbUpdateException or TimeoutException && !cancellationToken.IsCancellationRequested)
        {
            // #323: hvataju se samo tehničke greške baze (Npgsql, EF, timeout) na granici modula;
            // API se i bez baze pokreće (InMemory nije moguć jer je connection string zadat, pa se samo upozorava).
            // Bez sadržaja ključa u poruci: loguje se samo razlog greške baze.
            logger.LogWarning("LabVisibility: baza nije spremna, demo podaci nisu upisani: {Message}", ex.Message);
        }
    }
}
