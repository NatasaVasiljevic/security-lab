using Platform.Membership.Contracts;

namespace Platform.Membership.Infrastructure.Courses;

/// <summary>
/// Van Development okruženja, dok ne postoji pravi izvor kurseva: nijedan kurs "ne postoji",
/// pa nijedan upis ne prolazi (fail-closed).
/// </summary>
public sealed class UnavailableCourseReader : ICourseReader
{
    // #323: otkazan zahtev vraća otkazan ValueTask, bez bacanja izuzetka (isto kao ACC-05).
    public ValueTask<CourseInfo?> FindAsync(Guid courseId, CancellationToken cancellationToken = default) =>
        cancellationToken.IsCancellationRequested
            ? ValueTask.FromCanceled<CourseInfo?>(cancellationToken)
            : ValueTask.FromResult<CourseInfo?>(null);
}