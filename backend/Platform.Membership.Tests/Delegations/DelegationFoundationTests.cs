using Platform.Access.Domain.Constants;
using Platform.Audit.Contracts;
using Platform.Membership.Application;
using Platform.Membership.Domain;
using Platform.Membership.Tests.Testing;

namespace Platform.Membership.Tests.Delegations;

// ACC-07-1: lista radnji koje smeju da se delegiraju, audit događaji i zapis o isteku.
[TestFixture]
public sealed class DelegationFoundationTests
{
    private static readonly Guid Course = Guid.NewGuid();
    private static readonly Guid Assistant = Guid.NewGuid();
    private static readonly Guid Teacher = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 11, 22, 10, 0, 0, TimeSpan.Zero);

    // Review #441, tačka 3: delegira se samo radnja čija prava operacija prihvata delegaciju.
    // Za sada je to audit.events.read (politika Tima 12); LAB i ACC-04 dodaju svoju kad je podrže.
    [Test]
    public void Only_actions_whose_operation_accepts_a_delegation_can_be_delegated()
    {
        Assert.That(DelegationActions.Delegable, Is.EquivalentTo(new[] { "audit.events.read" }));
        Assert.That(DelegationActions.IsDelegable("audit.events.read"), Is.True);
    }

    [TestCase("course.member.enroll")]
    [TestCase("course.member.delegation.grant")]
    [TestCase("lab.draft.manage")]
    [TestCase("lab.read")]
    [TestCase("attempt.read.course")]
    [TestCase("attempt.review")]
    [TestCase("AUDIT.EVENTS.READ")]
    [TestCase("")]
    [TestCase(null)]
    public void Other_actions_cannot_be_delegated(string? action)
    {
        Assert.That(DelegationActions.IsDelegable(action), Is.False);
    }

    [Test]
    public void Delegable_actions_exist_in_the_Access_catalog()
    {
        var known = AccessActions.All.Select(a => a.Id).ToHashSet(StringComparer.Ordinal);

        Assert.That(DelegationActions.Delegable, Is.SubsetOf(known));
    }

    [Test]
    public void Audit_event_names_the_course_the_assistant_and_the_action()
    {
        var delegation = Grant(Now.AddDays(7));

        var draft = DelegationAuditEvents.Granted(delegation);

        Assert.That(draft.EventType, Is.EqualTo(AuditEventTypes.CourseDelegationGranted));
        Assert.That(draft.Outcome, Is.EqualTo(AuditOutcome.Success));
        Assert.That(draft.CourseId, Is.EqualTo(Course));
        var assistant = new AuditResourceRef(AuditResourceTypes.Account, Assistant.ToString("D"));
        Assert.That(draft.Resource, Is.EqualTo(assistant));
        Assert.That(draft.Details!["action"], Is.EqualTo("lab.read"));
        Assert.That(draft.Details["delegationId"], Is.EqualTo(delegation.Id.ToString("D")));
    }

    [Test]
    public void Expiry_can_be_recorded_once_and_only_after_expiry()
    {
        var delegation = Grant(Now.AddHours(1));

        Assert.That(delegation.MarkExpiryRecorded(Now).Error, Is.EqualTo(MemberError.NotExpired));

        var first = delegation.MarkExpiryRecorded(Now.AddHours(2));

        Assert.That(first.IsSuccess, Is.True);
        Assert.That(delegation.ExpiryRecordedAt, Is.EqualTo(Now.AddHours(2)));
        Assert.That(delegation.MarkExpiryRecorded(Now.AddHours(3)).Error, Is.EqualTo(MemberError.ExpiryAlreadyRecorded));
        Assert.That(delegation.ExpiryRecordedAt, Is.EqualTo(Now.AddHours(2)));
    }

    [Test]
    public void Revoked_delegation_has_no_expiry_record()
    {
        var delegation = Grant(Now.AddHours(1));
        delegation.Revoke(Teacher, Now);

        Assert.That(delegation.MarkExpiryRecorded(Now.AddHours(2)).Error, Is.EqualTo(MemberError.NotExpired));
        Assert.That(delegation.ExpiryRecordedAt, Is.Null);
    }

    // Review #441, tačka 4: posle upisanog isteka opoziv ne uspeva ni sa ranije pročitanim vremenom,
    // pa u auditu ne mogu da budu i istek i opoziv iste delegacije.
    [Test]
    public void Recorded_expiry_cannot_be_revoked_even_with_an_earlier_clock()
    {
        var delegation = Grant(Now.AddHours(1));
        delegation.MarkExpiryRecorded(Now.AddHours(2));

        var revoked = delegation.Revoke(Teacher, Now.AddMinutes(59));

        Assert.That(revoked.Error, Is.EqualTo(MemberError.NotActive));
        Assert.That(delegation.RevokedAt, Is.Null);
        Assert.That(delegation.StateAt(Now.AddMinutes(59)), Is.EqualTo(DelegationState.Expired));
    }

    // Review #441, tačka 4: donja granica GrantedAt <= now pri proveri pristupa.
    [Test]
    public void Delegation_grants_access_only_from_GrantedAt_until_expiry()
    {
        var delegation = Grant(Now.AddHours(1));

        Assert.That(delegation.GrantsAccessAt(Now.AddSeconds(-1)), Is.False);
        Assert.That(delegation.GrantsAccessAt(Now), Is.True);
        Assert.That(delegation.GrantsAccessAt(Now.AddMinutes(59)), Is.True);
        Assert.That(delegation.GrantsAccessAt(Now.AddHours(1)), Is.False);
        // Opoziv i dalje može i pre GrantedAt (satovi servera se razlikuju), da nastavnik ne bi čekao.
        Assert.That(delegation.Revoke(Teacher, Now.AddSeconds(-1)).IsSuccess, Is.True);
    }

    private static CourseDelegation Grant(DateTimeOffset expiresAt) =>
        TestDelegations.Grant(Course, Assistant, "lab.read", Teacher, Now, expiresAt);
}
