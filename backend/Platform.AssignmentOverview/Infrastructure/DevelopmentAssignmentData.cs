using Platform.Assignments.Domain.Enums;
using Platform.Assignments.Domain.Models;

namespace Platform.AssignmentOverview.Infrastructure;

// ASN-02: privremeni podaci za lokalni razvoj dok moduli za upise i dodele nemaju implementaciju.
public static class DevelopmentAssignmentData
{
    // Isti ID kao nalog student@example.com iz razvojnog seed-a identiteta.
    public const string StudentId = "22222222-2222-2222-2222-222222222222";

    // Isti ID-jevi i nazivi kao razvojni kursevi Tima 21 (ACC-01), da se lista poklapa sa ostatkom platforme.
    public const string CourseOib = "21000000-0000-0000-0000-000000000001";
    public const string CourseSecurity = "21000000-0000-0000-0000-000000000002";
    public const string CourseOther = "21000000-0000-0000-0000-000000000003";

    public static IReadOnlyDictionary<string, string> CourseNames { get; } =
        new Dictionary<string, string>
        {
            [CourseOib] = "Osnove informacione bezbednosti",
            [CourseSecurity] = "Bezbednost veb aplikacija",
            [CourseOther] = "OIB — prethodna generacija"
        };

    // ASN-07: nazivi razvojnih laboratorija, po reviziji iz dodele.
    public static IReadOnlyDictionary<string, string> LabTitles { get; } =
        new Dictionary<string, string>
        {
            ["rev-sql-injection-1"] = "SQL injection: osnove",
            ["rev-sql-injection-2"] = "SQL injection: napredno",
            ["rev-xss-1"] = "XSS: osnove",
            ["rev-xss-2"] = "XSS: napredno",
            ["rev-csrf-1"] = "CSRF: osnove"
        };

    public static readonly Guid OibAssignmentId = Guid.Parse("a0000000-0000-0000-0000-000000000001");
    public static readonly Guid SecurityAssignmentId = Guid.Parse("a0000000-0000-0000-0000-000000000002");
    public static readonly Guid OtherCourseAssignmentId = Guid.Parse("a0000000-0000-0000-0000-000000000003");

    private static readonly DateTimeOffset Due = new(2027, 1, 31, 22, 59, 0, TimeSpan.Zero);

    // ASN-07: isti ID kao nalog teacher@example.com; predaje oba kursa studenta, ali ne i treći kurs.
    public const string TeacherId = "44444444-4444-4444-4444-444444444444";

    public static IReadOnlyList<string> TeacherCourses { get; } = [CourseOib, CourseSecurity];

    public static IReadOnlyDictionary<string, string[]> Enrollments { get; } =
        new Dictionary<string, string[]>
        {
            [StudentId] = [CourseOib, CourseSecurity]
        };

    public static IReadOnlyList<Assignment> CreateAssignments() =>
    [
        new Assignment(OibAssignmentId, CourseOib, "rev-sql-injection-1", null, Due, 3, AssignmentScope.Course),
        new Assignment(SecurityAssignmentId, CourseSecurity, "rev-xss-1", null, Due, 2, AssignmentScope.Course),

        // Kurs na koji student nije upisan; ne sme da se pojavi u njegovoj listi.
        new Assignment(OtherCourseAssignmentId, CourseOther, "rev-csrf-1", null, Due, 1, AssignmentScope.Course),

        // ASN-07: dodele sa preduslovima, za prikaz „zaključano“.
        .. DevelopmentLockData.CreateAssignments()
    ];
}
