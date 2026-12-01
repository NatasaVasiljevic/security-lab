using System.Data.Common;
using Team21.Acc.Core.Interfaces;
using Team21.Acc.Infrastructure.Courses.Services;

namespace Team21.Acc.Tests.Support;

internal sealed class TestCourseAudit(IAuditTrail trail) : ICourseAudit
{
    public async ValueTask<bool> RecordChangeAsync(
        CourseAuditChange change, Guid courseId, Guid actorId, DbTransaction transaction, CancellationToken ct)
    {
        var action = change == CourseAuditChange.Created ? "course.create" : "course.archive";
        await trail.RecordAsync(action, courseId, AuditOutcome.Success, ct);
        return true;
    }

    public Task RecordCreationDeniedAsync() =>
        trail.RecordAsync("course.create", Guid.Empty, AuditOutcome.Denied);

    public Task RecordArchiveDeniedAsync() =>
        trail.RecordAsync("course.archive", Guid.Empty, AuditOutcome.Denied);
}
