using Microsoft.AspNetCore.Http;
using Platform.Access.Middleware;
using Platform.Access.Domain.Models;
using Platform.Identity.Interfaces.Access;

namespace Platform.Identity.Services.Access;

public sealed class ResolverAccessSubjectProvider(IRequestSubjectResolver resolver)
    : IAccessSubjectProvider
{
    public ValueTask<SubjectRef?> GetSubjectAsync(
        HttpContext httpContext,
        CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(resolver.Resolve(httpContext));
}