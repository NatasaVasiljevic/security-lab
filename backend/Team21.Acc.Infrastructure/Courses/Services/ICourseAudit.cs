using System.Data.Common;

namespace Team21.Acc.Infrastructure.Courses.Services;

public interface ICourseAudit
{
    ValueTask<bool> RecordChangeAsync(
        CourseAuditChange change, Guid courseId, Guid actorId, DbTransaction transaction, CancellationToken ct);

    Task RecordCreationDeniedAsync();
    Task RecordArchiveDeniedAsync();
}

public enum CourseAuditChange
{
    Created,
    Archived
}
