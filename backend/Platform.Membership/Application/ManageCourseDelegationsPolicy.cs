
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Platform.Access.Contracts;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Membership.Contracts;
using Platform.Membership.Domain;

namespace Platform.Membership.Application;

/// <summary>
/// ACC-07-3: ko sme da daje, opoziva i pregleda delegacije u kursu: aktivni nastavnik
/// TOG kursa ili administrator. Asistent ne može sam sebi da da prava, a student ništa.
/// Isto pravilo kao EnrollCourseMemberPolicy (ACC-02-4).
/// </summary>
public sealed class ManageCourseDelegationsPolicy(
    IConfiguration configuration,
    IMembershipStore store,
    ILogger<ManageCourseDelegationsPolicy>? logger = null) : IAccessPolicy
{
    private readonly ILogger log = logger ?? NullLogger<ManageCourseDelegationsPolicy>.Instance;

    public string Id => "course.delegation.manage.teacher-or-admin";
    public string Version => "v1";

    public async ValueTask<bool> EvaluateAsync(
        AccessRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.Action is not (DelegationActions.Grant or DelegationActions.Revoke or DelegationActions.Read)
            || request.Subject is null
            || request.Subject.State != AccountState.Active
            || !Guid.TryParse(request.Subject.Id, out var callerId)
            || callerId == Guid.Empty
            || request.Resource is null
            || request.Resource.Type != DelegationActions.CourseResourceType
            || !Guid.TryParse(request.Resource.Id, out var courseId)
            || courseId == Guid.Empty)
        {
            return false;
        }

        // Administratori se prepoznaju isto kao u Identity modulu.
        var admins = configuration
            .GetSection("Identity:AdminAccountIds")
            .Get<string[]>() ?? [];

        if (admins.Contains(request.Subject.Id, StringComparer.Ordinal))
        {
            return true;
        }

        var membership = await store.FindActiveAsync(
            courseId,
            callerId,
            cancellationToken);

        if (membership.Status is ReadStatus.Unavailable or ReadStatus.Failed)
        {
            // Ugovor IAccessPolicy (Tim 3) ima samo da/ne: greška baze je odbijanje (fail-closed, #323).
            // Zapis u log-u razlikuje grešku baze od "nije nastavnik" (isto kao EnrollCourseMemberPolicy).
            log.Log(
                membership.Status == ReadStatus.Unavailable ? LogLevel.Warning : LogLevel.Error,
                "Delegation permission could not be checked: the membership database returned {Status}. CorrelationId: {CorrelationId}",
                membership.Status, request.CorrelationId);
            return false;
        }

        return membership.IsFound
            && membership.Value.CourseId == courseId
            && membership.Value.AccountId == callerId
            && membership.Value.Role == MemberRole.Teacher
            && membership.Value.Status == MemberStatus.Active;
    }
}
