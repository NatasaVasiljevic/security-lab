using Microsoft.AspNetCore.Http;
using Platform.Access.Domain.Models;
using Platform.Identity.Interfaces.Access;

namespace Platform.Identity.Services.Access;

public sealed class UnauthenticatedSubjectResolver : IRequestSubjectResolver
{
    public SubjectRef? Resolve(HttpContext context) => null;
}