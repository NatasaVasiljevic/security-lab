
using Platform.Membership.Domain;

namespace Platform.Membership.Tests.Domain;

// ACC-07-1: pravila samog zapisa o delegaciji. Greške su kodovi (MemberError), ne izuzeci (#323).
[TestFixture]
public sealed class CourseDelegationTests
{
    private const string Action = "course.member.enroll";
    private static readonly Guid Course = Guid.NewGuid();
    private static readonly Guid Assistant = Guid.NewGuid();
    private static readonly Guid Teacher = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 11, 5, 10, 0, 0, TimeSpan.Zero);

    [Test]
    public void Grant_records_who_what_and_until_when()
    {
        var granted = CourseDelegation.Grant(Course, Assistant, Action, Teacher, Now, Now.AddDays(7));

        Assert.That(granted.IsSuccess, Is.True);
        Assert.That(granted.Error, Is.Null);
        var delegation = granted.Value!;
        Assert.That(delegation.Id, Is.Not.EqualTo(Guid.Empty));
        Assert.That(delegation.CourseId, Is.EqualTo(Course));
        Assert.That(delegation.GranteeId, Is.EqualTo(Assistant));
        Assert.That(delegation.Action, Is.EqualTo(Action));
        Assert.That(delegation.GrantedBy, Is.EqualTo(Teacher));
        Assert.That(delegation.GrantedAt, Is.EqualTo(Now));
        Assert.That(delegation.ExpiresAt, Is.EqualTo(Now.AddDays(7)));
        Assert.That(delegation.RevokedAt, Is.Null);
        Assert.That(delegation.StateAt(Now), Is.EqualTo(DelegationState.Active));
    }

    [Test]
    public void Times_are_stored_in_utc()
    {
        var local = new DateTimeOffset(2026, 11, 5, 11, 0, 0, TimeSpan.FromHours(1));

        var delegation = CourseDelegation.Grant(Course, Assistant, Action, Teacher, local, local.AddHours(1)).Value!;

        Assert.That(delegation.GrantedAt.Offset, Is.EqualTo(TimeSpan.Zero));
        Assert.That(delegation.ExpiresAt.Offset, Is.EqualTo(TimeSpan.Zero));
        Assert.That(delegation.GrantedAt, Is.EqualTo(local));
    }

    [Test]
    public void Grant_rejects_missing_ids_and_delegating_to_oneself()
    {
        Assert.That(CourseDelegation.Grant(Guid.Empty, Assistant, Action, Teacher, Now, Now.AddDays(1)).Error,
            Is.EqualTo(MemberError.CourseRequired));
        Assert.That(CourseDelegation.Grant(Course, Guid.Empty, Action, Teacher, Now, Now.AddDays(1)).Error,
            Is.EqualTo(MemberError.AccountRequired));
        Assert.That(CourseDelegation.Grant(Course, Assistant, Action, Guid.Empty, Now, Now.AddDays(1)).Error,
            Is.EqualTo(MemberError.ActorRequired));
        Assert.That(CourseDelegation.Grant(Course, Teacher, Action, Teacher, Now, Now.AddDays(1)).Error,
            Is.EqualTo(MemberError.SelfDelegation));
    }

    [Test]
    public void Grant_rejects_missing_action()
    {
        Assert.That(CourseDelegation.Grant(Course, Assistant, " ", Teacher, Now, Now.AddDays(1)).Error,
            Is.EqualTo(MemberError.ActionRequired));
        Assert.That(CourseDelegation.Grant(Course, Assistant, null, Teacher, Now, Now.AddDays(1)).Error,
            Is.EqualTo(MemberError.ActionRequired));
        Assert.That(CourseDelegation.Grant(Course, Assistant, new string('a', 65), Teacher, Now, Now.AddDays(1)).Error,
            Is.EqualTo(MemberError.ActionRequired));
    }

    [Test]
    public void Grant_rejects_expiry_that_is_not_in_the_future()
    {
        var now = CourseDelegation.Grant(Course, Assistant, Action, Teacher, Now, Now);
        var past = CourseDelegation.Grant(Course, Assistant, Action, Teacher, Now, Now.AddMinutes(-1));

        Assert.That(now.Error, Is.EqualTo(MemberError.ExpiryNotInFuture));
        Assert.That(past.Error, Is.EqualTo(MemberError.ExpiryNotInFuture));
        Assert.That(past.Value, Is.Null);
    }

    [Test]
    public void Delegation_expires_exactly_at_expires_at()
    {
        var delegation = Delegation(Now.AddHours(1));

        Assert.That(delegation.IsActiveAt(Now.AddMinutes(59)), Is.True);
        Assert.That(delegation.StateAt(Now.AddHours(1)), Is.EqualTo(DelegationState.Expired));
        Assert.That(delegation.IsActiveAt(Now.AddDays(1)), Is.False);
    }

    [Test]
    public void Revoke_keeps_the_record_with_who_and_when()
    {
        var delegation = Delegation(Now.AddDays(7));

        var revoked = delegation.Revoke(Teacher, Now.AddDays(1));

        Assert.That(revoked.IsSuccess, Is.True);
        Assert.That(delegation.StateAt(Now.AddDays(1)), Is.EqualTo(DelegationState.Revoked));
        Assert.That(delegation.RevokedAt, Is.EqualTo(Now.AddDays(1)));
        Assert.That(delegation.RevokedBy, Is.EqualTo(Teacher));
        Assert.That(delegation.GrantedBy, Is.EqualTo(Teacher));
        // Opozvana ostaje opozvana i posle roka; istorija se ne menja.
        Assert.That(delegation.StateAt(Now.AddDays(30)), Is.EqualTo(DelegationState.Revoked));
    }

    [Test]
    public void Revoked_or_expired_delegation_cannot_be_revoked()
    {
        var revoked = Delegation(Now.AddDays(7));
        revoked.Revoke(Teacher, Now);
        var expired = Delegation(Now.AddHours(1));

        Assert.That(revoked.Revoke(Teacher, Now.AddHours(1)).Error, Is.EqualTo(MemberError.NotActive));
        Assert.That(expired.Revoke(Teacher, Now.AddHours(2)).Error, Is.EqualTo(MemberError.NotActive));
        // Odbijen opoziv ne menja zapis: ostaje prvi opoziv, a istekla delegacija nije opozvana.
        Assert.That(revoked.RevokedAt, Is.EqualTo(Now));
        Assert.That(expired.RevokedAt, Is.Null);
    }

    [Test]
    public void Revoke_without_an_actor_is_rejected_and_changes_nothing()
    {
        var delegation = Delegation(Now.AddDays(7));

        var result = delegation.Revoke(Guid.Empty, Now);

        Assert.That(result.Error, Is.EqualTo(MemberError.ActorRequired));
        Assert.That(delegation.StateAt(Now), Is.EqualTo(DelegationState.Active));
        Assert.That(delegation.RevokedBy, Is.Null);
    }

    private static CourseDelegation Delegation(DateTimeOffset expiresAt) =>
        CourseDelegation.Grant(Course, Assistant, Action, Teacher, Now, expiresAt).Value!;
}
