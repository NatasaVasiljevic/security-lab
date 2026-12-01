namespace Platform.LabLocalization.Application;

// Inside the namespace: otherwise "LabLocalization" would mean the namespace Platform.LabLocalization, not the class.
using Platform.LabLocalization.Domain;

public interface ILabLocalizationRepository
{
    Task<LabLocalization?> GetAsync(Guid revisionId, LabLanguage language, CancellationToken ct = default);

    /// <summary>
    /// Stores a new translation. A revision has at most one per language, so a second one
    /// fails with CONFLICT and the stored one is kept.
    /// </summary>
    Task<LocalizationResult<LabLocalization>> AddAsync(LabLocalization localization, CancellationToken ct = default);
}
