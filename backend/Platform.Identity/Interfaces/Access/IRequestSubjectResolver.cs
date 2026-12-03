using Microsoft.AspNetCore.Http;
using Platform.Access.Domain.Models;

namespace Platform.Identity.Interfaces.Access;

public interface IRequestSubjectResolver
{
    SubjectRef? Resolve(HttpContext context);
}