using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Platform.Access.Contracts;
using Platform.Access.Domain.Models;
using Platform.Membership.Contracts;
using Platform.Membership.Domain;
using Platform.Access.Domain.Enums;

namespace Platform.Membership.Application;

public sealed class EnrollCourseMemberPolicy(
    IConfiguration configuration,
    IMembershipStore store,
    ILogger<EnrollCourseMemberPolicy>? logger = null) : IAccessPolicy
{
    private readonly ILogger log = logger ?? NullLogger<EnrollCourseMemberPolicy>.Instance;

    public string Id => "course.member.enroll.teacher-or-admin";
    public string Version => "v1";



    public async ValueTask<bool> EvaluateAsync(
        AccessRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.Action != MembershipActions.EnrollMember ||
            request.Subject is null ||
        request.Subject.State != AccountState.Active ||
            !Guid.TryParse(request.Subject.Id, out var callerId) ||
            callerId == Guid.Empty ||
            request.Resource is null ||
            request.Resource.Type != MembershipActions.CourseResourceType ||
            !Guid.TryParse(request.Resource.Id, out var courseId) ||
            courseId == Guid.Empty)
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

        // Ostali moraju biti aktivni nastavnici konkretnog kursa.
        var membership = await store.FindActiveAsync(
            courseId,
            callerId,
            cancellationToken);

        if (membership.Status is ReadStatus.Unavailable or ReadStatus.Failed)
        {
            // Ugovor IAccessPolicy (Tim 3) ima samo da/ne: greška baze je odbijanje (fail-closed, #323).
            // Zapis u log-u razlikuje grešku baze od "nije nastavnik".
            log.Log(
                membership.Status == ReadStatus.Unavailable ? LogLevel.Warning : LogLevel.Error,
                "Enrollment permission could not be checked: the membership database returned {Status}. CorrelationId: {CorrelationId}",
                membership.Status, request.CorrelationId);
            return false;
        }

        return membership.IsFound &&
               membership.Value.CourseId == courseId &&
               membership.Value.AccountId == callerId &&
               membership.Value.Role == MemberRole.Teacher &&
               membership.Value.Status == MemberStatus.Active;
    }
}