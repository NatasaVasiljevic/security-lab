using Platform.Audit.Contracts;
using Platform.Api.Services.Audit;

namespace Platform.Api.Security.RevisionAuthorization;

public interface IRevisionAuditContextProvider
{
    AuditMappingResult<AuditContext> GetContext();
}
