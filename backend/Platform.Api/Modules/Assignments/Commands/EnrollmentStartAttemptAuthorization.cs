// ASN-04 TIM 15 (member 4: authorization), implemented by Team 16 with Team 15's consent
using Platform.Assignments.Contracts;

namespace Platform.Api.Modules.Assignments.Commands;

/// <summary>
/// ASN-04: only an active student of the assignment's course may start an attempt.
/// The question is answered by the central membership source through <see cref="ICourseEnrollmentCheck"/>
/// (ASN-05, <c>CourseMembershipEnrollmentCheck</c>), so the rule exists in one place.
/// The course always comes from the stored assignment, never from the request (StartAttemptService passes it).
/// Fails closed: an empty ID or an error in the membership source gives <c>false</c>; cancellation passes through.
/// Group membership and availability are checked later by StartAttemptService.
/// </summary>
public sealed class EnrollmentStartAttemptAuthorization(ICourseEnrollmentCheck enrollment) : IStartAttemptAuthorization
{
    public async ValueTask<bool> CanStartAsync(
        string studentId,
        Guid assignmentId,
        string courseId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(studentId) || assignmentId == Guid.Empty || string.IsNullOrWhiteSpace(courseId))
        {
            return false;
        }

        try
        {
            return await enrollment.IsActiveStudentAsync(studentId, courseId, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return false;
        }
    }
}
