// ASN-05 TIM 13
using Platform.Access.Contracts;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Access.Middleware;
using Platform.Api.Services.Identity;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Models.Sessions;
using Platform.Identity.Services.Sessions;
using Platform.Api.Middleware;
using Platform.Assignments.Contracts;

namespace Platform.Api.Modules.Assignments;

public static class AssignmentActions
{
    // A student asks for the assignments they may see. Authenticated scope and no resource type:
    // the caller is the subject; visibility of each assignment is decided per assignment in the service.
    public const string ListVisible = "assignment.list.visible";

    // A student opens one assignment by ID. Same scope as the list; visibility is decided in AssignmentLookupService.
    public const string ReadVisible = "assignment.read.visible";
}

// ACC-05 policy for assignment.list.visible: an active account and no resource in the request.
// It only lets the request reach the service; it does not grant visibility of any assignment.
public sealed class AssignmentListPolicy : IAccessPolicy
{
    public string Id => AssignmentActions.ListVisible;

    public string Version => "1";

    public ValueTask<bool> EvaluateAsync(AccessRequest request, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(request.Subject is { State: AccountState.Active } && request.Resource is null);
}

// The central Access middleware gets the subject for the assignment list from the server-side session,
// never from the request. Only the assignment list route is handled here (recognised by endpoint metadata,
// not by path); every other route goes to the inner provider.
// A missing, unknown, revoked or expired session, a blocked or archived account and a session that is not
// fully authenticated (MFA pending) all give no subject, so Access answers 401.
public sealed class AssignmentSubjectProvider(IAccessSubjectProvider inner, ISessionManager sessions)
    : IAccessSubjectProvider
{
    public static bool AppliesTo(HttpContext http) =>
        http.GetEndpoint()?.Metadata.GetMetadata<IAccessRequirementMetadata>()?.Action
            is AssignmentActions.ListVisible or AssignmentActions.ReadVisible;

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

// Answers the Assignments module's enrollment question from the central membership source
// (IMembershipReader), so the module never reads membership storage itself (ACC-17).
// Fails closed: IDs that are not GUIDs, a missing membership, another role or a non-active status give false.
public sealed class CourseMembershipEnrollmentCheck(IMembershipReader memberships) : ICourseEnrollmentCheck
{
    public async ValueTask<bool> IsActiveStudentAsync(
        string studentId,
        string courseId,
        CancellationToken cancellationToken = default)
    {
        if (!Guid.TryParse(studentId, out var account) || account == Guid.Empty ||
            !Guid.TryParse(courseId, out var course) || course == Guid.Empty)
        {
            return false;
        }

        var membership = await memberships.GetAsync(account, course, cancellationToken);

        return membership is { Role: CourseRole.Student, Status: MembershipStatus.Active };
    }
}

// ACC-05 policy for assignment.read.visible: an active account and no resource in the request.
// The assignment ID is not a resource here: AssignmentLookupService decides visibility from the stored
// assignment, and a missing and a hidden assignment give the same answer.
public sealed class AssignmentReadPolicy : IAccessPolicy
{
    public string Id => AssignmentActions.ReadVisible;

    public string Version => "1";

    public ValueTask<bool> EvaluateAsync(AccessRequest request, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(request.Subject is { State: AccountState.Active } && request.Resource is null);
}
