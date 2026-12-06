using Platform.LabMetadata;
using Platform.Laboratories.Infrastructure.Persistence;
using Platform.LaboratoryPersistence.Application;

namespace Platform.Api.Modules.Laboratories.Application;

public enum LabSearchStatus
{
    Ok,
    InvalidQuery,
    Unauthenticated,
    FiltersUnavailable,
    Forbidden,
    Unavailable,
    Canceled
}

public sealed record LabSearchHit(Guid Id, string Title, string Status, DateTimeOffset CreatedAt);

public sealed record LabSearchResult(LabSearchStatus Status, IReadOnlyList<LabSearchHit> Items, bool Truncated)
{
    public static LabSearchResult Ok(IReadOnlyList<LabSearchHit> items, bool truncated) =>
        new(LabSearchStatus.Ok, items, truncated);

    public static readonly LabSearchResult InvalidQuery = new(LabSearchStatus.InvalidQuery, [], false);
    public static readonly LabSearchResult FiltersUnavailable = new(LabSearchStatus.FiltersUnavailable, [], false);
    public static readonly LabSearchResult Unavailable = new(LabSearchStatus.Unavailable, [], false);
    public static readonly LabSearchResult Canceled = new(LabSearchStatus.Canceled, [], false);
}

public sealed class LaboratorySearchService(
    LaboratorySearchAccess access,
    ILogger<LaboratorySearchService> logger,
    ILaboratoryMetadataReader? metadataReader = null)
{
    public const int MaxResults = 50;

    public async Task<LabSearchResult> SearchAsync(
        string? query, IIdentityContext caller, CancellationToken cancellationToken,
        LabSearchFilters? filters = null)
    {
        var search = await PersistenceOperation.RunAsync(
            () => SearchCoreAsync(query, caller, filters ?? LabSearchFilters.Empty, cancellationToken),
            cancellationToken);
        if (cancellationToken.IsCancellationRequested)
            return LabSearchResult.Canceled;

        return search is PersistenceResult<LabSearchResult>.Success { Value: var result }
            ? result
            : LabSearchResult.Unavailable;
    }

    private async Task<LabSearchResult> SearchCoreAsync(
        string? query, IIdentityContext caller, LabSearchFilters criteria, CancellationToken cancellationToken)
    {
        var (accessStatus, callerId) = access.Authorize(caller);
        if (accessStatus != LabSearchStatus.Ok)
        {
            return new(accessStatus, [], false);
        }

        if ((query?.Any(char.IsControl) ?? false) || !criteria.IsValid)
        {
            return LabSearchResult.InvalidQuery;
        }

        string key = string.Empty;
        if (!string.IsNullOrWhiteSpace(query))
        {
            if (!LabTitleSearch.TryCreateKey(query, out string? titleKey))
            {
                return LabSearchResult.InvalidQuery;
            }

            key = titleKey;
        }

        if (criteria.HasValues && metadataReader is null)
        {
            return LabSearchResult.FiltersUnavailable;
        }

        var candidates = new List<(LabSearchHit Hit, string Folded)>();
        await foreach (var (laboratory, publishedContent) in access.ListVisibleAsync(caller, callerId, cancellationToken))
        {
            if (cancellationToken.IsCancellationRequested)
                return LabSearchResult.Canceled;

            string title = publishedContent?.Title ?? laboratory.Title;
            if (!LabTitleSearch.TryFold(title, out string? folded))
                return LabSearchResult.Unavailable;

            if (!folded.Contains(key, StringComparison.Ordinal))
            {
                continue;
            }

            if (criteria.HasValues && metadataReader is not null)
            {
                LaboratoryMetadata? metadata = await metadataReader.GetAsync(laboratory.Id, cancellationToken);
                if (metadata is null || !criteria.Matches(metadata))
                {
                    continue;
                }
            }

            string status = publishedContent?.State.ToString() ?? laboratory.Status.ToString();
            candidates.Add((new LabSearchHit(laboratory.Id, title, status, laboratory.CreatedAt), folded));
        }

        if (cancellationToken.IsCancellationRequested)
            return LabSearchResult.Canceled;

        List<LabSearchHit> matches = candidates
            .OrderBy(x => x.Folded.StartsWith(key, StringComparison.Ordinal) ? 0 : 1)
            .ThenBy(x => x.Folded, StringComparer.Ordinal)
            .ThenBy(x => x.Hit.CreatedAt)
            .ThenBy(x => x.Hit.Id)
            .Take(MaxResults + 1)
            .Select(x => x.Hit)
            .ToList();

        bool truncated = matches.Count > MaxResults;
        if (truncated)
        {
            matches.RemoveAt(MaxResults);
        }

        logger.LogInformation(
            "Laboratory search: by={CallerId} queryLength={QueryLength} results={ResultCount} truncated={Truncated}",
            callerId, key.Length, matches.Count, truncated);

        return LabSearchResult.Ok(matches, truncated);
    }
}
