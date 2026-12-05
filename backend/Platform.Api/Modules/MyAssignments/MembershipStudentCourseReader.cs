using Platform.Access.Contracts;
using Platform.Access.Domain.Enums;
using Platform.AssignmentOverview.Contracts;
using Team21.Acc.Core.Courses;

namespace Platform.Api.Modules.MyAssignments;

// ASN-02 TIM 16 (Danica): pravi izvor za IStudentCourseReader, umesto razvojnih podataka.
// Kursevi dolaze od tima 21 (ICourseService, ACC-01), a da je student na kursu Student + Active
// proverava centralni modul clanstava (IMembershipReader, ACC-02); to pokriva i ACC-17.
// Isti izvor clanstava koristi i servis tima 13 (grupe), pa se provere ne razilaze.
// Bez izuzetaka: kad bilo sta ne uspe, vraca praznu listu (student ne vidi nista).
public sealed class MembershipStudentCourseReader(
    ICourseService courses,
    IMembershipReader memberships) : IStudentCourseReader
{
    public async ValueTask<IReadOnlyCollection<string>> GetActiveCourseIdsAsync(
        string studentId,
        CancellationToken cancellationToken = default)
    {
        // 1. ID studenta mora biti ispravan GUID; inace nema kurseva.
        if (!Guid.TryParse(studentId, out Guid student) || student == Guid.Empty)
        {
            return Array.Empty<string>();
        }

        // 2. Kursevi prijavljenog korisnika od tima 21; greska znaci praznu listu.
        var list = await courses.GetCoursesAsync(cancellationToken);
        if (!list.IsSuccess || list.Value is null)
        {
            return Array.Empty<string>();
        }

        var result = new List<string>();

        foreach (CourseDto course in list.Value)
        {
            // 3. Arhiviran kurs nije aktivan.
            if (course.ArchivedAt is not null)
            {
                continue;
            }

            // 4. Samo aktivno clanstvo u ulozi studenta (ACC-02; pokriva i ACC-17).
            var membership = await memberships.GetAsync(student, course.Id, cancellationToken);
            if (membership is { Role: CourseRole.Student, Status: MembershipStatus.Active })
            {
                result.Add(course.Id.ToString("D"));
            }
        }

        return result;
    }
}