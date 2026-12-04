// ASN-04 / ASN-06 TIM 15 (member 5: audit and API)
using Platform.Access.Contracts;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Access.Middleware;
using Platform.Api.Middleware;
using Platform.Api.Services.Identity;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Models.Sessions;
using Platform.Identity.Services.Sessions;

namespace Platform.Api.Modules.Assignments.Commands;

public static class AssignmentCommandActions
{
    // ASN-04: a student starts an attempt on one assignment.
    public const string AttemptStart = "assignment.attempt.start";

    // ASN-06: an instructor gives one student a later deadline on one assignment.
    public const string DeadlineExtend = "assignment.deadline.extend";
}

// ACC-05 gate for assignment.attempt.start: an active account and no resource in the request.
// It only lets the request reach the use case. Whether this student may start an attempt on this assignment
// is decided by StartAttemptService through IStartAttemptAuthorization (member 4), never here.
public sealed class AssignmentAttemptStartPolicy : IAccessPolicy
{
    public string Id => AssignmentCommandActions.AttemptStart;

    public string Version => "1";

    public ValueTask<bool> EvaluateAsync(AccessRequest request, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(request.Subject is { State: AccountState.Active } && request.Resource is null);
}

// ACC-05 gate for assignment.deadline.extend. The instructor check for the assignment's course is made by
// ExtendDeadlineService through IDeadlineExtensionAuthorization (member 4), never here.
public sealed class AssignmentDeadlineExtendPolicy : IAccessPolicy
{
    public string Id => AssignmentCommandActions.DeadlineExtend;

    public string Version => "1";

    public ValueTask<bool> EvaluateAsync(AccessRequest request, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(request.Subject is { State: AccountState.Active } && request.Resource is null);
}

// Subject for the two command routes, taken from the server-side session only (cookie -> ISessionManager).
// Recognised by endpoint metadata, not by path; every other route goes to the inner provider.
// A missing, unknown, revoked or expired session, a blocked or archived account and a session that is not fully
// authenticated (MFA pending) all give no subject, so the central Access middleware answers 401.
public sealed class AssignmentCommandSubjectProvider(IAccessSubjectProvider inner, ISessionManager sessions)
    : IAccessSubjectProvider
{
    public static bool AppliesTo(HttpContext http) =>
        http.GetEndpoint()?.Metadata.GetMetadata<IAccessRequirementMetadata>()?.Action
            is AssignmentCommandActions.AttemptStart or AssignmentCommandActions.DeadlineExtend;

    public async ValueTask<SubjectRef?> GetSubjectAsync(
        HttpContext httpContext,
        CancellationToken cancellationToken = default)
    {
        if (!AppliesTo(httpContext))
        {
            return await inner.GetSubjectAsync(httpContext, cancellationToken);
        }

        var token = httpContext.Request.Cookies[SessionCookie.Name];
        if (string.IsNullOrWhiteSpace(token))
        {
            return null;
        }

        var session = httpContext.Items[SessionCheckMiddleware.SessionItemKey] as ValidateSession
            ?? await sessions.ValidateAsync(token, cancellationToken);

        return session is { Level: AuthLevel.Active } && session.UserId != Guid.Empty
            ? new SubjectRef(session.UserId.ToString("D"), AccountState.Active)
            : null;
    }
}

/// <summary>
/// The actor of the current request, set once by the controller from the session subject that the central
/// Access middleware has already accepted. The audit adapter reads the actor only from here, never from the
/// request body, a header or a use-case argument (AUD-01: actor from the trusted server context).
/// </summary>
public sealed class AssignmentRequestActor
{
    public string? ActorId { get; private set; }

    public bool TrySet(string actorId)
    {
        if (ActorId is not null || !Guid.TryParse(actorId, out var id) || id == Guid.Empty)
        {
            return false;
        }

        ActorId = id.ToString("D");
        return true;
    }
}
