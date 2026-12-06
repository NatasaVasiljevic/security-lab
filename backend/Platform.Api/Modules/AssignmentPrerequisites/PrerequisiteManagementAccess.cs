using Platform.Access.Contracts;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Access.Middleware;
using Platform.Api.Middleware;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Models.Sessions;
using Platform.Identity.Services.Sessions;

namespace Platform.Api.Modules.AssignmentPrerequisites;

public static class PrerequisiteManagementActions
{
    // ASN-07: nastavnik kursa čita, dodaje i uklanja preduslove dodela tog kursa.
    public const string Manage = "assignment.prerequisite.manage";

    public const string ResourceType = "course";
}

/// <summary>
/// ASN-07: preduslove sme da menja samo aktivan nastavnik kursa iz rute. Uloga se čita iz centralnog
/// izvora članstava (ACC-17), nikad iz zahteva. Student, asistent i nastavnik drugog kursa dobijaju odbijanje.
/// </summary>
public sealed class PrerequisiteManagementPolicy(IServiceScopeFactory scopes) : IAccessPolicy
{
    public string Id => PrerequisiteManagementActions.Manage;

    public string Version => "1";

    public async ValueTask<bool> EvaluateAsync(AccessRequest request, CancellationToken cancellationToken = default)
    {
        if (request.Action != PrerequisiteManagementActions.Manage ||
            request.Subject is not { State: AccountState.Active } subject ||
            !Guid.TryParse(subject.Id, out var accountId) || accountId == Guid.Empty ||
            request.Resource is not { Type: PrerequisiteManagementActions.ResourceType } resource ||
            !Guid.TryParse(resource.Id, out var courseId) || courseId == Guid.Empty)
        {
            return false;
        }

        await using var scope = scopes.CreateAsyncScope();
        var memberships = scope.ServiceProvider.GetRequiredService<IMembershipReader>();
        var membership = await memberships.GetAsync(accountId, courseId, cancellationToken);

        return membership is { Role: CourseRole.Teacher, Status: MembershipStatus.Active } &&
               membership.AccountId == accountId &&
               membership.CourseId == courseId;
    }
}

/// <summary>
/// ASN-07: subjekat za rute preduslova iz serverske sesije. Bez važeće, potpuno prijavljene sesije
/// nema subjekta, pa centralni Access middleware vraća 401. Ostale rute idu unutrašnjem provajderu.
/// </summary>
public sealed class PrerequisiteManagementSubjectProvider(IAccessSubjectProvider inner, ISessionManager sessions)
    : IAccessSubjectProvider
{
    public static bool AppliesTo(HttpContext http) =>
        http.GetEndpoint()?.Metadata.GetMetadata<IAccessRequirementMetadata>()?.Action
            is PrerequisiteManagementActions.Manage;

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
