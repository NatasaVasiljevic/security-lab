using Platform.AssignmentOverview.Contracts;

namespace Platform.AssignmentOverview.Infrastructure;

// Privremeni nazivi laboratorija za Development, uz privremene dodele.
public sealed class DevelopmentLabTitleReader : ILabTitleReader
{
    public ValueTask<IReadOnlyDictionary<string, string>> GetTitlesAsync(
        IReadOnlyCollection<string> labRevisionIds,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyDictionary<string, string> titles = labRevisionIds
            .Distinct(StringComparer.Ordinal)
            .Where(DevelopmentAssignmentData.LabTitles.ContainsKey)
            .ToDictionary(id => id, id => DevelopmentAssignmentData.LabTitles[id], StringComparer.Ordinal);

        return ValueTask.FromResult(titles);
    }
}
