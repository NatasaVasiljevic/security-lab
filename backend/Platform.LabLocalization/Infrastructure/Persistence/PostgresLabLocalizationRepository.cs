namespace Platform.LabLocalization.Infrastructure.Persistence;

// Inside the namespace: otherwise "LabLocalization" would mean the namespace Platform.LabLocalization, not the class.
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using Platform.LabLocalization.Application;
using Platform.LabLocalization.Domain;

/// <summary>
/// Translations in PostgreSQL: they survive a restart and every API instance sees the same ones.
/// The primary key (revision, language) makes a second translation a CONFLICT even when two requests race.
/// Technical failures (no database, lost connection) are not expected results and stay exceptions;
/// the endpoint turns them into 500 without details.
/// </summary>
public sealed class PostgresLabLocalizationRepository(string connectionString, TimeProvider clock, IDraftRevisionLock drafts)
    : ILabLocalizationRepository
{
    private const string UniqueViolation = "23505";

    private readonly DbContextOptions<LabLocalizationDbContext> _options =
        LabLocalizationDbContext.CreateOptions(connectionString);

    public async Task<LabLocalization?> GetAsync(Guid revisionId, LabLanguage language, CancellationToken ct = default)
    {
        if (revisionId == Guid.Empty || !Enum.IsDefined(language))
            return null;

        await using var db = new LabLocalizationDbContext(_options);
        var code = LabLocalizationDbContext.ToCode(language);
        var row = await db.Translations.AsNoTracking()
            .SingleOrDefaultAsync(value => value.RevisionId == revisionId && value.Language == code, ct);
        if (row is null)
            return null;

        // A row that no longer meets the domain rules is not shown; the reader falls back to the revision's text.
        var restored = LabLocalization.Create(row.RevisionId, language, row.Title, row.Description, row.Instructions);
        return restored.IsSuccess ? restored.Value : null;
    }

    public async Task<LocalizationResult<LabLocalization>> AddAsync(LabLocalization localization, CancellationToken ct = default)
    {
        await using var db = new LabLocalizationDbContext(_options);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Provera nacrta i upis su u istoj transakciji, pod zakljucanom revizijom (vidi IDraftRevisionLock).
        if (!await drafts.LockIfDraftAsync(
                db.Database.GetDbConnection(), transaction.GetDbTransaction(), localization.RevisionId, ct))
            return LocalizationResult<LabLocalization>.Failure(LocalizationErrorCodes.RevisionNotDraft);

        db.Translations.Add(new LabTranslationRow
        {
            RevisionId = localization.RevisionId,
            Language = LabLocalizationDbContext.ToCode(localization.Language),
            Title = localization.Title,
            Description = localization.Description,
            Instructions = localization.Instructions,
            CreatedAt = clock.GetUtcNow().ToUniversalTime()
        });

        try
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return LocalizationResult<LabLocalization>.Success(localization);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: UniqueViolation })
        {
            return LocalizationResult<LabLocalization>.Failure(LocalizationErrorCodes.Conflict);
        }
    }

    /// <summary>Creates or updates the lab_localization schema. Used by the Development host, the seed script and tests.</summary>
    public static async Task MigrateAsync(string connectionString, CancellationToken ct = default)
    {
        await using var db = new LabLocalizationDbContext(LabLocalizationDbContext.CreateOptions(connectionString));
        await db.Database.MigrateAsync(ct);
    }
}
