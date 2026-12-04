using Microsoft.AspNetCore.Http;
using Platform.Access.Middleware;
using Platform.Audit.Application.CourseView;
using Platform.Audit.Contracts;

namespace Platform.Audit.Infrastructure.AspNet;

/// <summary>
/// Uses the existing authenticated Access pipeline, not headers, query filters, HttpContext.User
/// claims selected by a caller, or a development fallback introduced by Audit.
/// S-14's route/session integration remains a host responsibility (PR #433).
/// </summary>
internal sealed class HttpCourseAuditViewContextProvider(
    IHttpContextAccessor contexts,
    IAccessSubjectProvider subjects,
    ICorrelationContext correlation) : ICourseAuditViewContextProvider
{
    public async ValueTask<CourseAuditViewContext?> GetCurrentAsync(CancellationToken cancellationToken = default)
    {
        var http = contexts.HttpContext;
        if (http is null)
            return null;

        var result = await subjects.GetSubjectResultAsync(http, cancellationToken).ConfigureAwait(false);
        return new CourseAuditViewContext(
            result?.Value,
            correlation.CorrelationId,
            result is null || result.Error is not null);
    }
}
