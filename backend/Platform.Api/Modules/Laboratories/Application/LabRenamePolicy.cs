using Platform.LabVisibility.Contracts;

namespace Platform.Api.Modules.Laboratories.Application;

// LAB-03: stabilni kodovi odluke pri preimenovanju. Klijent ih ne vidi; pisu se u serverski log.
public static class LabRenameCodes
{
    public const string CourseTeacher = "CourseTeacher";
    public const string NoCourse = "NoCourse";
    public const string NotCourseTeacher = "NotCourseTeacher";
    public const string NotOwner = "NotOwner";
}

public sealed record LabRenameDecision(bool Allowed, string Code);

// LAB-03 (KT2): ko sme da preimenuje laboratoriju. Kurs dolazi iz sacuvane laboratorije, nikad iz zahteva.
// Podrazumevano odbijanje: dozvoljen je samo nastavnik na kursu laboratorije koji je i autor.
public static class LabRenamePolicy
{
    public static LabRenameDecision DecideRename(Guid courseId, CourseRole roleOnCourse, bool isCreator)
    {
        // Laboratorija bez kursa je van dozvoljenog konteksta i ne menja se.
        if (courseId == Guid.Empty)
        {
            return new LabRenameDecision(false, LabRenameCodes.NoCourse);
        }

        // Student, korisnik van kursa i nepoznata uloga ne preimenuju.
        if (roleOnCourse != CourseRole.Teacher)
        {
            return new LabRenameDecision(false, LabRenameCodes.NotCourseTeacher);
        }

        // Vlasnistvo iz LAB-01: nastavnik menja samo svoje laboratorije.
        return isCreator
            ? new LabRenameDecision(true, LabRenameCodes.CourseTeacher)
            : new LabRenameDecision(false, LabRenameCodes.NotOwner);
    }
}
