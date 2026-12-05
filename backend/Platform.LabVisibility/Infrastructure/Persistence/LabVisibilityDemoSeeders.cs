using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Platform.LabVisibility.Contracts;

namespace Platform.LabVisibility.Infrastructure.Persistence;

// Upisuje demo laboratorije u skladište koje aplikacija stvarno koristi. Implementaciju bira
// composition root (AddLabVisibility), pa LabVisibilityDemoSeed ne proverava konkretan tip skladišta.
public interface ILabVisibilityDemoSeeder
{
    Task SeedAsync(IReadOnlyList<LabVisibilityDemoSeed.DemoLab> labs, CancellationToken cancellationToken = default);
}

// Lokalni rad bez baze, CI i testni host: sadržaj i ključ idu u memoriju.
public sealed class InMemoryLabVisibilityDemoSeeder(
    InMemoryLabPublicContentReader reader,
    InMemoryEvaluatorKeyStore keys,
    ILogger<InMemoryLabVisibilityDemoSeeder> logger) : ILabVisibilityDemoSeeder
{
    public async Task SeedAsync(IReadOnlyList<LabVisibilityDemoSeed.DemoLab> labs, CancellationToken cancellationToken = default)
    {
        foreach (var (content, key) in labs)
        {
            reader.Save(content);
            var saved = await keys.SaveAsync(key, cancellationToken);
            if (!saved.IsSuccess)
                logger.LogWarning("LabVisibility: demo ključ za {LabId} nije upisan u memoriju.", content.LabId);
        }

        logger.LogInformation("LabVisibility: InMemory skladište, demo laboratorije su u memoriji.");
    }
}

// PostgreSQL: primeni migracije i upiše demo laboratorije koje još ne postoje.
public sealed class EfLabVisibilityDemoSeeder(
    IDbContextFactory<LabVisibilityDbContext> dbFactory,
    ILogger<EfLabVisibilityDemoSeeder> logger) : ILabVisibilityDemoSeeder
{
    public async Task SeedAsync(IReadOnlyList<LabVisibilityDemoSeed.DemoLab> labs, CancellationToken cancellationToken = default)
    {
        try
        {
            await using (var db = await dbFactory.CreateDbContextAsync(cancellationToken))
            {
                await db.Database.MigrateAsync(cancellationToken);

                foreach (var (content, key) in labs)
                {
                    if (await db.PublicContents.AnyAsync(x => x.LabId == content.LabId, cancellationToken))
                        continue;

                    // Neuspeh ništa ne dodaje u kontekst, pa se ta laboratorija preskače, a ostale se upisuju.
                    var added = LabVisibilityDemoSeed.AddLabWithKey(db, content, key);
                    if (!added.IsSuccess)
                        logger.LogWarning("LabVisibility: demo laboratorija {LabId} nije ispravna i preskače se.", content.LabId);
                }

                // Jedan SaveChanges = jedna transakcija: sadržaj i ključ se upišu zajedno ili ništa.
                await db.SaveChangesAsync(cancellationToken);
            }

            logger.LogInformation("LabVisibility: migracije primenjene, demo laboratorije upisane u PostgreSQL.");
        }
        catch (Exception ex) when (ex is DbException or DbUpdateException or TimeoutException && !cancellationToken.IsCancellationRequested)
        {
            // #323: hvataju se samo tehničke greške baze (Npgsql, EF, timeout) na granici modula;
            // API se pokreće i bez baze, pa se samo upozorava. Loguje se samo tip greške:
            // poruka greške baze može da sadrži host ili ime baze.
            logger.LogWarning("LabVisibility: baza nije spremna, demo podaci nisu upisani ({ErrorType}).", ex.GetType().Name);
        }
    }
}
