using Platform.AssignmentOverview.Contracts;

namespace Platform.AssignmentOverview.Infrastructure;

// Privremeni nazivi kurseva za Development, uz privremene upise i dodele.
public sealed class DevelopmentCourseNameReader : ICourseNameReader
{
    public ValueTask<IReadOnlyDictionary<string, string>> GetNamesAsync(
        IReadOnlyCollection<string> courseIds,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyDictionary<string, string> names = courseIds
            .Distinct(StringComparer.Ordinal)
            .Where(DevelopmentAssignmentData.CourseNames.ContainsKey)
            .ToDictionary(id => id, id => DevelopmentAssignmentData.CourseNames[id], StringComparer.Ordinal);

        return ValueTask.FromResult(names);
    }
}
