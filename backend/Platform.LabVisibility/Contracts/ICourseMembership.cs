namespace Platform.LabVisibility.Contracts;

public enum CourseRole
{
    None,
    Student,
    Teacher
}

// Uloga korisnika na kursu za LabVisibility i module koji ga koriste. Produkciona implementacija
// je adapter nad ACC-02 (AccCourseMembership); asistent je None dok se ne definiše drugačije (#299).
public interface ICourseMembership
{
    ValueTask<CourseRole> GetRoleAsync(Guid courseId, Guid userId, CancellationToken cancellationToken = default);
}
