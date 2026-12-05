using System.Data.Common;

namespace Platform.Membership.Contracts;

public interface ICourseEnrollmentLock
{
    // The caller owns the transaction and keeps it open through the membership and Audit writes.
    ValueTask<CourseEnrollmentLockResult> LockForEnrollmentAsync(
        Guid courseId, DbTransaction transaction, CancellationToken cancellationToken = default);
}

public enum CourseEnrollmentLockResult
{
    Unavailable,
    Open,
    Archived,
    NotFound
}
