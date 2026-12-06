using Platform.LabMetadata;
using Platform.Laboratories.Infrastructure.Persistence;
using Platform.LaboratoryPersistence.Application;

namespace Platform.Api.Modules.Laboratories.Application;

public sealed record LabSearchFilterOptions(
    LabSearchStatus Status,
    IReadOnlyDictionary<string, IReadOnlyList<string>> Values,
    bool MetadataAvailable);

public sealed class LaboratorySearchOptionsService(
    LaboratorySearchAccess access,
    ILaboratoryMetadataReader? metadataReader = null)
{
    public async Task<LabSearchFilterOptions> GetAsync(IIdentityContext caller, CancellationToken cancellationToken)
    {
        var options = await PersistenceOperation.RunAsync(() => GetCoreAsync(caller, cancellationToken), cancellationToken);
        if (cancellationToken.IsCancellationRequested)
            return Empty(LabSearchStatus.Canceled);

        return options is PersistenceResult<LabSearchFilterOptions>.Success { Value: var result }
            ? result
            : Empty(LabSearchStatus.Unavailable);
    }

    private async Task<LabSearchFilterOptions> GetCoreAsync(IIdentityContext caller, CancellationToken cancellationToken)
    {
        var (status, callerId) = access.Authorize(caller);
        if (status != LabSearchStatus.Ok)
            return Empty(status);

        var options = LabSearchFilterCatalog.All.ToDictionary(filter => filter.OptionsProperty, filter => filter.FixedOptions);
        if (metadataReader is null)
            return new(LabSearchStatus.Ok, options, false);

        var fromMetadata = new List<(string OptionsProperty, Func<LaboratoryMetadata, IEnumerable<string>> Read, HashSet<string> Values)>();
        foreach (var filter in LabSearchFilterCatalog.All)
        {
            if (filter.ReadOptions is { } read)
                fromMetadata.Add((filter.OptionsProperty, read, new(StringComparer.OrdinalIgnoreCase)));
        }

        await foreach (var (laboratory, _) in access.ListVisibleAsync(caller, callerId, cancellationToken))
        {
            if (cancellationToken.IsCancellationRequested)
                return Empty(LabSearchStatus.Canceled);

            var metadata = await metadataReader.GetAsync(laboratory.Id, cancellationToken);
            if (metadata is null)
                continue;

            foreach (var filter in fromMetadata)
                filter.Values.UnionWith(filter.Read(metadata));
        }

        foreach (var filter in fromMetadata)
            options[filter.OptionsProperty] = filter.Values.Order(StringComparer.OrdinalIgnoreCase).ToArray();

        return new(LabSearchStatus.Ok, options, true);
    }

    private static LabSearchFilterOptions Empty(LabSearchStatus status) =>
        new(status, new Dictionary<string, IReadOnlyList<string>>(), false);
}
