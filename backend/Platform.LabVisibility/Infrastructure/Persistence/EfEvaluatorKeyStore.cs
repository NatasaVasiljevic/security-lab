using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Platform.LabVisibility.Contracts;
using Platform.LabVisibility.Domain;

namespace Platform.LabVisibility.Infrastructure.Persistence;

// Jedina klasa koja čita lab_evaluator_key. Koristi je samo EvaluatorKeyReader (Kovačević).
// Singleton: za svaki poziv otvara nov DbContext iz fabrike (DbContext nije thread-safe).
// #323 (AUT-04-15): neispravan ključ u bazi (npr. ručno obrisan odgovor) nije izuzetak. GetAsync vraća null,
// pa ocenjivanje nema ključ i ne može da oceni pogrešno (fail closed), i diže alarm bez odgovora.
public sealed class EfEvaluatorKeyStore(
    IDbContextFactory<LabVisibilityDbContext> dbFactory,
    ILogger<EfEvaluatorKeyStore>? logger = null) : IEvaluatorKeyStore
{
    public static readonly EventId StoredKeyInvalid = new(6212, "LabVisibilityStoredKeyInvalid");
    public static readonly EventId KeyStoreUnavailable = new(6213, "LabVisibilityKeyStoreUnavailable");

    private readonly ILogger log = logger ?? NullLogger<EfEvaluatorKeyStore>.Instance;

    // #323 / ADR-004: tehnička greška baze se hvata ovde, na granici modula. Čitanje tada vraća null
    // (ocenjivanje nema ključ, fail closed), a upis Failure(storage.unavailable). Greška pre potvrde transakcije
    // ostavlja stari ključ; ako veza pukne tokom CommitAsync, ishod je nepoznat (baza je možda potvrdila upis).
    // Ponovljen upis je tada bezbedan, jer uvek zamenjuje ceo ključ.
    // Otkazivanje pozivaoca se ne hvata (propagira se).
    private static bool IsStorageFailure(Exception ex, CancellationToken cancellationToken) =>
        ex is DbException or DbUpdateException or TimeoutException or InvalidOperationException { InnerException: DbException }
        && !cancellationToken.IsCancellationRequested;

    // Samo ID laboratorije, radnja i tip greške; poruka izuzetka može da nosi host ili ime baze.
    private void LogUnavailable(Guid labId, string operation, Exception ex) =>
        log.LogError(
            KeyStoreUnavailable,
            "LabVisibility: evaluator key store unavailable. Lab: {LabId}, Operation: {Operation}, ErrorType: {ErrorType}",
            labId,
            operation,
            ex.GetType().Name);

    public async ValueTask<EvaluatorKey?> GetAsync(Guid labId, CancellationToken cancellationToken = default)
    {
        try
        {
            return await ReadAsync(labId, cancellationToken);
        }
        catch (Exception ex) when (IsStorageFailure(ex, cancellationToken))
        {
            LogUnavailable(labId, "read", ex);
            return null;
        }
    }

    private async ValueTask<EvaluatorKey?> ReadAsync(Guid labId, CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);

        // EvaluatorKey.Create traži javni sadržaj da proveri da svaki zadatak ima tačno jedan odgovor.
        var contentRow = await db.PublicContents
            .AsNoTracking()
            .Include(x => x.Tasks)
            .SingleOrDefaultAsync(x => x.LabId == labId, cancellationToken);

        if (contentRow is null)
            return null;

        var keyRows = await db.EvaluatorKeys
            .AsNoTracking()
            .Where(x => x.LabId == labId)
            .ToListAsync(cancellationToken);

        if (keyRows.Count == 0)
            return null;

        var key = LabVisibilityMapping.ToDomain(contentRow).Bind(content =>
        {
            var answers = LabVisibilityResults.Collect(
                keyRows.Select(row => TaskAnswerKey.Create(row.TaskId, row.ExpectedAnswer)));

            return answers.Bind(validAnswers => EvaluatorKey.Create(content, validAnswers));
        });

        return key.Match<EvaluatorKey?>(
            value => value,
            code =>
            {
                // Samo ID laboratorije i kod greške; nikad tačan odgovor.
                log.LogError(
                    StoredKeyInvalid,
                    "LabVisibility: invalid evaluator key in database. Lab: {LabId}, Code: {Code}",
                    labId,
                    code);
                return null;
            });
    }

    public async ValueTask<LabVisibilityResult> SaveAsync(EvaluatorKey key, CancellationToken cancellationToken = default)
    {
        try
        {
            return await SaveInTransactionAsync(key, cancellationToken);
        }
        catch (Exception ex) when (IsStorageFailure(ex, cancellationToken))
        {
            // Pre potvrde: transakcija se na Dispose poništava i stari ključ ostaje.
            // Tokom CommitAsync: ishod je nepoznat; pozivalac dobija 503 i ponavlja ceo upis.
            LogUnavailable(key.LabId, "write", ex);
            return new LabVisibilityResult.Failure(LabVisibilityErrorCodes.StorageUnavailable);
        }
    }

    private async ValueTask<LabVisibilityResult> SaveInTransactionAsync(EvaluatorKey key, CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);

        // Stari ključ se menja celim novim, u jednoj transakciji.
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);

        // T27: red laboratorije se zaključava do kraja transakcije (FOR UPDATE) i stanje se proverava
        // tek pod lock-om. Objava (EfLabPublicationStateStore) menja isti red uslovnim UPDATE-om, pa
        // jedna operacija čeka drugu: ili upis ide pre objave, ili upis posle objave vidi Published i odustaje.
        var states = await db.Database
            .SqlQuery<string>($"""SELECT state AS "Value" FROM lab_visibility.lab_public_content WHERE lab_id = {key.LabId} FOR UPDATE""")
            .ToListAsync(cancellationToken);

        // Rano vraćanje: transakcija se ne potvrđuje, pa se na Dispose poništi i lock se pušta.
        if (states.Count == 0)
            return new LabVisibilityResult.Failure(LabVisibilityErrorCodes.LabNotFound);

        if (states[0] != nameof(LabVisibilityState.Draft))
            return new LabVisibilityResult.Failure(LabVisibilityErrorCodes.StateChanged);

        await db.EvaluatorKeys
            .Where(x => x.LabId == key.LabId)
            .ExecuteDeleteAsync(cancellationToken);

        db.EvaluatorKeys.AddRange(LabVisibilityMapping.ToRows(key));
        await db.SaveChangesAsync(cancellationToken);

        await tx.CommitAsync(cancellationToken);
        return LabVisibilityResult.Ok;
    }
}
