using Platform.Access.Domain.Models;

namespace Platform.Audit.Application.CourseView;

/// <summary>Trusted per-call context, never populated from CourseAuditQuery filters.</summary>
internal sealed record CourseAuditViewContext(
    SubjectRef? Subject, string? CorrelationId, bool SourceFailed = false);

/// <summary>
/// Server adapter boundary. Tests may replace it; production resolves the existing Access subject
/// provider and S-10 correlation context. No identity, membership or delegation cache belongs here.
/// </summary>
internal interface ICourseAuditViewContextProvider
{
    ValueTask<CourseAuditViewContext?> GetCurrentAsync(CancellationToken cancellationToken = default);
}
