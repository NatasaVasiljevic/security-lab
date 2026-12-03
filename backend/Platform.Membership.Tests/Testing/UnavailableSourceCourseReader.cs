using Platform.Membership.Contracts;

namespace Platform.Membership.Tests.Testing;

/// <summary>Izvor kurseva koji ne radi (npr. baza ACC-01): svaki upit vraća Unavailable (#323).</summary>
internal sealed class UnavailableSourceCourseReader : ICourseReader
{
    public ValueTask<ReadResult<CourseInfo>> FindAsync(Guid courseId, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(ReadResult<CourseInfo>.Unavailable);
}