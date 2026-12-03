using Platform.Audit.Contracts;
using Platform.Membership.Domain;

namespace Platform.Membership.Application;

/// <summary>
/// ACC-02 / AUD-01: upis je promena prava, pa se beleži course.member.role.changed (none -> student).
/// Šema događaja je u katalogu Tima 12 (AuditEventCatalog).
/// </summary>
public static class MembershipAuditEvents
{
    /// <summary>
    /// Vraća null kada članstvo nije zadato ili mu uloga nije poznata (#323: bez izuzetka).
    /// Bez audit zapisa nema ni upisa: EfMembershipStore tada vraća Unavailable.
    /// </summary>
    public static AuditEventDraft? Enrolled(CourseMember? member)
    {
        if (member is null || RoleName(member.Role) is not { } newRole)
        {
            return null;
        }

        return new AuditEventDraft(
            AuditEventTypes.CourseMemberRoleChanged,
            AuditOutcome.Success,
            CourseId: member.CourseId,
            Resource: new AuditResourceRef(AuditResourceTypes.Account, member.AccountId.ToString("D")),
            Details: new Dictionary<string, string>
            {
                ["oldRole"] = "none",
                ["newRole"] = newRole
            });
    }

    /// <summary>Naziv uloge iz Audit kataloga; null za nepoznatu ulogu.</summary>
    public static string? RoleName(MemberRole role) => role switch
    {
        MemberRole.Student => "student",
        MemberRole.Teacher => "teacher",
        MemberRole.Assistant => "assistant",
        _ => null
    };
}