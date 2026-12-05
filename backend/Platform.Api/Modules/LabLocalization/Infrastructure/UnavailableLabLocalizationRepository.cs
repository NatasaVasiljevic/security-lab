using Platform.LabLocalization.Application;
using Platform.LabLocalization.Domain;
// Unutar ovog namespace-a ime LabLocalization označava namespace, ne domensku klasu.
using LabTranslation = Platform.LabLocalization.Domain.LabLocalization;

namespace Platform.Api.Modules.LabLocalization.Infrastructure;

// Van Development/Testing okruženja bez ConnectionStrings:Laboratories: prevod se nikad ne čuva tiho u memoriji.
// Čitanje vraća srpski tekst revizije, a upis daje 503 STORAGE_UNAVAILABLE (isto pravilo kao LAB-01 skladište).
public sealed class UnavailableLabLocalizationRepository : ILabLocalizationRepository
{
    public Task<LabTranslation?> GetAsync(Guid revisionId, LabLanguage language, CancellationToken ct = default) =>
        Task.FromResult<LabTranslation?>(null);

    public Task<LocalizationResult<LabTranslation>> AddAsync(LabTranslation localization, CancellationToken ct = default) =>
        Task.FromResult(LocalizationResult<LabTranslation>.Failure(LocalizationErrorCodes.StorageUnavailable));
}
