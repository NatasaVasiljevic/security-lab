using Platform.Membership.Contracts;

namespace Platform.Membership.Infrastructure.Courses;

/// <summary>
/// Van Development okruženja, dok ne postoji pravi izvor kurseva: nijedan kurs "ne postoji",
/// pa nijedan upis ne prolazi (fail-closed).
/// </summary>
public sealed class UnavailableCourseReader : ICourseReader
{
    // #323: otkazan zahtev vraća otkazan ValueTask, bez bacanja izuzetka (isto kao ACC-05).
    // NotFound (404 course_not_found), kao i do sada; pravi izvor kurseva donosi Tim 21 (Team21CourseReader).
    public ValueTask<ReadResult<CourseInfo>> FindAsync(Guid courseId, CancellationToken cancellationToken = default) =>
        cancellationToken.IsCancellationRequested
            ? ValueTask.FromCanceled<ReadResult<CourseInfo>>(cancellationToken)
            : ValueTask.FromResult(ReadResult<CourseInfo>.NotFound);
}