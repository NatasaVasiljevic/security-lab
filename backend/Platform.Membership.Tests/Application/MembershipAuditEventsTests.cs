using Platform.Audit.Contracts;
using Platform.Membership.Application;
using Platform.Membership.Domain;

namespace Platform.Membership.Tests.Application;

// ACC-02 / AUD-01: sadržaj audit događaja o upisu. Nepoznat ulaz daje null, a ne izuzetak (#323).
[TestFixture]
public sealed class MembershipAuditEventsTests
{
    [Test]
    public void Enrollment_is_recorded_as_role_change_from_none_to_student()
    {
        var member = CourseMember.Enroll(
            Guid.NewGuid(), Guid.NewGuid(), MemberRole.Student, Guid.NewGuid(), DateTimeOffset.UtcNow).Value!;

        var draft = MembershipAuditEvents.Enrolled(member);

        Assert.That(draft, Is.Not.Null);
        Assert.That(draft!.EventType, Is.EqualTo(AuditEventTypes.CourseMemberRoleChanged));
        Assert.That(draft.Outcome, Is.EqualTo(AuditOutcome.Success));
        Assert.That(draft.CourseId, Is.EqualTo(member.CourseId));
        Assert.That(draft.Resource, Is.EqualTo(new AuditResourceRef(AuditResourceTypes.Account, member.AccountId.ToString("D"))));
        Assert.That(draft.Details!["oldRole"], Is.EqualTo("none"));
        Assert.That(draft.Details["newRole"], Is.EqualTo("student"));
    }

    [Test]
    public void Without_a_member_there_is_no_audit_event()
    {
        Assert.That(MembershipAuditEvents.Enrolled(null), Is.Null);
    }

    [Test]
    public void Unknown_role_has_no_audit_name()
    {
        Assert.That(MembershipAuditEvents.RoleName((MemberRole)42), Is.Null);
        Assert.That(MembershipAuditEvents.RoleName(MemberRole.Teacher), Is.EqualTo("teacher"));
    }
}
