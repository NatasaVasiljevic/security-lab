namespace Platform.LabLocalization.Infrastructure;

using System.Collections.Concurrent;
using Platform.LabLocalization.Application;
using Platform.LabLocalization.Domain;

/// <summary>
/// Translations in memory, lost on restart: for unit tests and for Development/Testing without
/// ConnectionStrings:Laboratories. The application otherwise uses PostgresLabLocalizationRepository.
/// </summary>
public sealed class InMemoryLabLocalizationRepository : ILabLocalizationRepository
{
    private readonly ConcurrentDictionary<(Guid RevisionId, LabLanguage Language), LabLocalization> _store = new();

    public Task<LabLocalization?> GetAsync(Guid revisionId, LabLanguage language, CancellationToken ct = default) =>
        Task.FromResult(_store.GetValueOrDefault((revisionId, language)));

    public Task<LocalizationResult<LabLocalization>> AddAsync(LabLocalization localization, CancellationToken ct = default) =>
        Task.FromResult(_store.TryAdd((localization.RevisionId, localization.Language), localization)
            ? LocalizationResult<LabLocalization>.Success(localization)
            : LocalizationResult<LabLocalization>.Failure(LocalizationErrorCodes.Conflict));
}
