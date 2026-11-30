using Microsoft.AspNetCore.Http;
using Platform.Access.Contracts;
using Platform.Access.Domain.Models;

namespace Platform.Access.Middleware;

public interface IAccessSubjectProvider
{
    ValueTask<SubjectRef?> GetSubjectAsync(
        HttpContext httpContext,
        CancellationToken cancellationToken = default);

    async ValueTask<AccessResult<SubjectRef>> GetSubjectResultAsync(
        HttpContext httpContext,
        CancellationToken cancellationToken = default) =>
        AccessResult<SubjectRef>.Success(await GetSubjectAsync(httpContext, cancellationToken).ConfigureAwait(false));
}