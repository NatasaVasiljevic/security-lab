using Platform.Audit.Contracts;
using Platform.Identity.Models.Audit;

namespace Platform.Api.Security.RevisionAuthorization;

public interface IRevisionAuditContextProvider
{
    AuditMappingResult<AuditContext> GetContext();
}
