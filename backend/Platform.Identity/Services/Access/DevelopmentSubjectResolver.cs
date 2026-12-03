using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Identity.Interfaces.Access;

namespace Platform.Identity.Services.Access;

public sealed class DevelopmentSubjectResolver(IConfiguration configuration) : IRequestSubjectResolver
{
    public SubjectRef? Resolve(HttpContext context)
    {
        var id = configuration["Identity:DevSubjectId"];
        return string.IsNullOrWhiteSpace(id) ? null : new SubjectRef(id, AccountState.Active);
    }
}