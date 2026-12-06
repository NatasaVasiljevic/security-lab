namespace Platform.LabLocalization.Application;

using Platform.LabLocalization.Domain;

/// <summary>
/// Adds a translation to a laboratory revision (LAB-07). It authorises first, on the server,
/// before touching any data, and it only ever stores text: the revision and its evaluator
/// are not changed. An existing translation is never overwritten.
/// Only a draft accepts translations, so published text cannot change without a new reviewed revision.
/// The default language is the revision's own text and is never stored as a translation.
/// A stored translation is recorded in the audit log (a privileged change, specification 2.1).
/// </summary>
public sealed class AddLabLocalization(
    ILocalizationAccess access,
    ILabRevisionReader revisions,
    ILabLocalizationRepository localizations,
    ILocalizationAudit audit)
{
    /// <summary>
    /// The language is required here: unlike a read, a missing value must not silently write the default language.
    /// A revision the actor may not translate gives FORBIDDEN whether or not it exists, so callers cannot probe for ids.
    /// A failure carries FORBIDDEN, INVALID_LANGUAGE, NOT_FOUND, REVISION_NOT_DRAFT, CONFLICT or a validation code from the domain.
    /// </summary>
    public async Task<LocalizationResult<LabLocalization>> ExecuteAsync(
        Guid actorId,
        Guid labId,
        Guid revisionId,
        string? language,
        string? title,
        string? description,
        string? instructions,
        CancellationToken ct = default)
    {
        if (!await access.IsAllowedAsync(actorId, LocalizationAction.AddTranslation, revisionId, ct))
            return LocalizationResult<LabLocalization>.Failure(LocalizationErrorCodes.Forbidden);

        if (string.IsNullOrWhiteSpace(language) || !LabLanguages.TryParse(language, out var parsedLanguage) ||
            parsedLanguage == LabLanguages.Default)
            return LocalizationResult<LabLocalization>.Failure(LocalizationErrorCodes.InvalidLanguage);

        if (await revisions.FindForLabAsync(labId, revisionId, ct) is not { } revision)
            return LocalizationResult<LabLocalization>.Failure(LocalizationErrorCodes.NotFound);

        if (!revision.IsDraft)
            return LocalizationResult<LabLocalization>.Failure(LocalizationErrorCodes.RevisionNotDraft);

        var created = LabLocalization.Create(revision.RevisionId, parsedLanguage, title, description, instructions);
        if (!created.IsSuccess)
            return created;

        var stored = await localizations.AddAsync(created.Value, ct);
        if (stored.IsSuccess)
            await audit.TranslationAddedAsync(labId, stored.Value);

        return stored;
    }
}
