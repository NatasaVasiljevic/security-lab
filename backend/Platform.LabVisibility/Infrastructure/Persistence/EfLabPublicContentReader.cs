using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Platform.LabVisibility.Contracts;
using Platform.LabVisibility.Domain;

namespace Platform.LabVisibility.Infrastructure.Persistence;

// Čita SAMO lab_public_content i lab_public_task. Tabelu lab_evaluator_key nikad ne dira.
// Singleton: za svaki poziv otvara nov DbContext iz fabrike (DbContext nije thread-safe).
// #323 (AUT-04-15): neispravan zapis u bazi nije izuzetak. Reader vraća null (isto kao nepostojeća
// laboratorija, pa korisnik dobija 404 i ništa se ne prikazuje) i diže alarm bez sadržaja.
public sealed class EfLabPublicContentReader(
    IDbContextFactory<LabVisibilityDbContext> dbFactory,
    ILogger<EfLabPublicContentReader>? logger = null) : ILabPublicContentReader
{
    public static readonly EventId StoredContentInvalid = new(6211, "LabVisibilityStoredContentInvalid");
    public static readonly EventId ContentStoreUnavailable = new(6214, "LabVisibilityContentStoreUnavailable");

    private readonly ILogger log = logger ?? NullLogger<EfLabPublicContentReader>.Instance;

    // #323 / ADR-004: nedostupna baza nije izuzetak za pozivaoca. Reader vraća null, pa use case odgovara
    // isto kao za nepostojeću laboratoriju (404, fail closed), a alarm nosi samo ID laboratorije i tip greške.
    public async ValueTask<LabPublicContent?> GetAsync(Guid labId, CancellationToken cancellationToken = default)
    {
        try
        {
            return await ReadAsync(labId, cancellationToken);
        }
        catch (Exception ex) when ((ex is DbException or DbUpdateException or TimeoutException
                                    or InvalidOperationException { InnerException: DbException })
                                   && !cancellationToken.IsCancellationRequested)
        {
            log.LogError(
                ContentStoreUnavailable,
                "LabVisibility: lab content store unavailable. Lab: {LabId}, ErrorType: {ErrorType}",
                labId,
                ex.GetType().Name);
            return null;
        }
    }

    private async ValueTask<LabPublicContent?> ReadAsync(Guid labId, CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);

        var row = await db.PublicContents
            .AsNoTracking()
            .Include(x => x.Tasks)
            .SingleOrDefaultAsync(x => x.LabId == labId, cancellationToken);

        if (row is null)
            return null;

        return LabVisibilityMapping.ToDomain(row).Match<LabPublicContent?>(
            content => content,
            code =>
            {
                // Samo ID laboratorije i kod greške; nikad naslov, zadaci ni opcije.
                log.LogError(
                    StoredContentInvalid,
                    "LabVisibility: invalid lab content in database. Lab: {LabId}, Code: {Code}",
                    labId,
                    code);
                return null;
            });
    }
}
