using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Platform.AssignmentPrerequisites.Contracts;
using Platform.AssignmentPrerequisites.Domain;
using Platform.AssignmentPrerequisites.Infrastructure.Persistence;

namespace Platform.AssignmentPrerequisites.Composition;

public enum AssignmentPrerequisitesDatabaseStatus
{
    // Šema je na poslednjoj migraciji, a početni preduslovi su upisani (ili su već bili tu).
    Ready = 1,

    // Baza se ne može dohvatiti; ništa nije menjano. Zahtevi koji čitaju preduslove dobijaju 503.
    DatabaseUnavailable = 2
}

public sealed record AssignmentPrerequisitesDatabaseResult(
    AssignmentPrerequisitesDatabaseStatus Status,
    int AddedCount);

// ASN-07: priprema PostgreSQL baze preduslova pri pokretanju (Development): migracija i početni podaci.
// Bez try/catch: dostupnost baze se proverava sa CanConnectAsync, koji vraća false umesto izuzetka.
public static class AssignmentPrerequisitesDatabase
{
    public static async Task<AssignmentPrerequisitesDatabaseResult> MigrateAndSeedAsync(
        IServiceProvider services,
        IEnumerable<AssignmentPrerequisite> seed,
        CancellationToken cancellationToken = default)
    {
        await using AsyncServiceScope scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AssignmentPrerequisitesDbContext>();

        if (!await db.Database.CanConnectAsync(cancellationToken))
        {
            return new AssignmentPrerequisitesDatabaseResult(AssignmentPrerequisitesDatabaseStatus.DatabaseUnavailable, 0);
        }

        // Primenjuje samo migracije koje fale; na već migriranoj bazi ne radi ništa.
        await db.Database.MigrateAsync(cancellationToken);

        // Upis ide kroz isto skladište kao i ostatak aplikacije (zaključavanje kursa, ON CONFLICT),
        // pa ponovno pokretanje ne pravi duplikate: već postojeća veza vraća Duplicate.
        var store = scope.ServiceProvider.GetRequiredService<IAssignmentPrerequisiteStore>();
        int added = 0;
        foreach (AssignmentPrerequisite prerequisite in seed)
        {
            if (await store.AddAsync(prerequisite, cancellationToken) == AddPrerequisiteOutcome.Added)
            {
                added++;
            }
        }

        return new AssignmentPrerequisitesDatabaseResult(AssignmentPrerequisitesDatabaseStatus.Ready, added);
    }
}
