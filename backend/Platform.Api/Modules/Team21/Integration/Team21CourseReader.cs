using Platform.Membership.Contracts;
using Team21.Acc.Core.Courses;

namespace Platform.Api.Modules.Team21.Integration;

internal sealed class Team21CourseReader(ICourseEnrollmentPolicy enrollmentPolicy) : ICourseReader
{
    public async ValueTask<CourseInfo?> FindAsync(Guid courseId, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
            return await ValueTask.FromCanceled<CourseInfo?>(cancellationToken);

        var decision = await enrollmentPolicy.CheckAsync(courseId, cancellationToken);
        return decision switch
        {
            CourseEnrollmentDecision.Open => new CourseInfo(courseId, IsArchived: false),
            CourseEnrollmentDecision.Archived => new CourseInfo(courseId, IsArchived: true),
            _ => null
        };
    }
}
