using Platform.Api.Middleware;
using Platform.Audit.Contracts;
using Platform.Identity.Models.Audit;
using Platform.Identity.Enums;
using Platform.Identity.Models.Sessions;

namespace Platform.Api.Security.RevisionAuthorization;

/// <summary>Uses only the server-validated session and server correlation middleware.</summary>
public sealed class RevisionAuditContextProvider(IHttpContextAccessor accessor) : IRevisionAuditContextProvider
{
    public AuditMappingResult<AuditContext> GetContext()
    {
        var http = accessor.HttpContext;
        if (http is null)
            return new AuditMappingResult<AuditContext>.Failure(AuditRejectionCode.InvalidContext);
        var session = http.Items[SessionCheckMiddleware.SessionItemKey] as ValidateSession
            ?? http.Items[RevisionRequestIdentity.SessionItemKey] as ValidateSession;
        var actor = session is { Level: AuthLevel.Active } && session.UserId != Guid.Empty
            ? AuditActor.ForUser(session.UserId) : AuditActor.Anonymous;
        return new AuditMappingResult<AuditContext>.Success(new AuditContext(actor, http.TraceIdentifier));
    }
}
