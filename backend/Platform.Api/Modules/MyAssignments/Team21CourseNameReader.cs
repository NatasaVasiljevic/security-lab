using Platform.AssignmentOverview.Contracts;
using Team21.Acc.Core.Courses;

namespace Platform.Api.Modules.MyAssignments;

// ASN-02: nazivi kurseva iz modula kurseva Tima 21 (ACC-01), preko njihovog ugovora.
// ICourseService sam proverava da je prijavljeni korisnik član kursa; za tuđi ili nepostojeći kurs
// vraća grešku, pa se naziv izostavlja. Ne čitamo njihovu bazu i ne bacamo izuzetke.
public sealed class Team21CourseNameReader(ICourseService courses) : ICourseNameReader
{
    public async ValueTask<IReadOnlyDictionary<string, string>> GetNamesAsync(
        IReadOnlyCollection<string> courseIds,
        CancellationToken cancellationToken = default)
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var courseId in courseIds.Distinct(StringComparer.Ordinal))
        {
            if (!Guid.TryParse(courseId, out var id) || id == Guid.Empty)
            {
                continue;
            }

            var course = await courses.GetCourseAsync(id, cancellationToken);
            if (course.IsSuccess && course.Value is { Name: { Length: > 0 } name })
            {
                names[courseId] = name;
            }
        }

        return names;
    }
}
