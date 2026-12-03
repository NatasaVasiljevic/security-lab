using Platform.Membership.Contracts;
using Platform.Membership.Infrastructure.Persistence;
using Team21.Acc.Core.Courses;

namespace Platform.Api.Modules.Team21.Integration;

internal sealed class Team21CourseReader(
    ICourseEnrollmentPolicy enrollmentPolicy, ILogger<Team21CourseReader>? logger = null) : ICourseReader
{
    public async ValueTask<ReadResult<CourseInfo>> FindAsync(Guid courseId, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
            return await ValueTask.FromCanceled<ReadResult<CourseInfo>>(cancellationToken);

        CourseEnrollmentDecision decision;
        try
        {
            decision = await enrollmentPolicy.CheckAsync(courseId, cancellationToken);
        }
        catch (Exception error) when (DatabaseFailures.IsDatabaseError(error))
        {
            if (cancellationToken.IsCancellationRequested)
                return await ValueTask.FromCanceled<ReadResult<CourseInfo>>(cancellationToken);

            if (DatabaseFailures.IsUnavailable(error))
                return ReadResult<CourseInfo>.Unavailable;

            logger?.LogError("The ACC-01 enrollment course source failed ({ErrorType}).", error.GetType().Name);
            return ReadResult<CourseInfo>.Failed;
        }

        if (cancellationToken.IsCancellationRequested)
            return await ValueTask.FromCanceled<ReadResult<CourseInfo>>(cancellationToken);

        return decision switch
        {
            CourseEnrollmentDecision.Open => ReadResult<CourseInfo>.Found(new CourseInfo(courseId, IsArchived: false)),
            CourseEnrollmentDecision.Archived => ReadResult<CourseInfo>.Found(new CourseInfo(courseId, IsArchived: true)),
            CourseEnrollmentDecision.NotFound => ReadResult<CourseInfo>.NotFound,
            _ => ReadResult<CourseInfo>.Failed
        };
    }
}
