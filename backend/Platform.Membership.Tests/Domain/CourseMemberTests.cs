
using Platform.Membership.Domain;

namespace Platform.Membership.Tests.Domain;

// ACC-02-2: pravila samog zapisa o članstvu. Neispravan ulaz se vraća kao MemberError (#323).
[TestFixture]
public sealed class CourseMemberTests
{
    private static readonly Guid Course = Guid.NewGuid();
    private static readonly Guid Student = Guid.NewGuid();
    private static readonly Guid Teacher = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 11, 4, 10, 0, 0, TimeSpan.Zero);

    [Test]
    public void Enroll_creates_active_membership_with_who_and_when()
    {
        var result = CourseMember.Enroll(Course, Student, MemberRole.Student, Teacher, Now);

        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Error, Is.Null);
        var member = result.Value!;
        Assert.That(member.Id, Is.Not.EqualTo(Guid.Empty));
        Assert.That(member.CourseId, Is.EqualTo(Course));
        Assert.That(member.AccountId, Is.EqualTo(Student));
        Assert.That(member.Role, Is.EqualTo(MemberRole.Student));
        Assert.That(member.Status, Is.EqualTo(MemberStatus.Active));
        Assert.That(member.EnrolledAt, Is.EqualTo(Now));
        Assert.That(member.EnrolledBy, Is.EqualTo(Teacher));
        Assert.That(member.LeftAt, Is.Null);
    }

    [Test]
    public void Enroll_stores_time_in_utc()
    {
        var local = new DateTimeOffset(2026, 11, 4, 11, 0, 0, TimeSpan.FromHours(1));

        var member = CourseMember.Enroll(Course, Student, MemberRole.Student, Teacher, local).Value!;

        Assert.That(member.EnrolledAt.Offset, Is.EqualTo(TimeSpan.Zero));
        Assert.That(member.EnrolledAt, Is.EqualTo(local));
    }

    [Test]
    public void Enroll_rejects_missing_course_account_or_actor()
    {
        var noCourse = CourseMember.Enroll(Guid.Empty, Student, MemberRole.Student, Teacher, Now);
        var noAccount = CourseMember.Enroll(Course, Guid.Empty, MemberRole.Student, Teacher, Now);
        var noActor = CourseMember.Enroll(Course, Student, MemberRole.Student, Guid.Empty, Now);

        Assert.That(noCourse.Error, Is.EqualTo(MemberError.CourseRequired));
        Assert.That(noAccount.Error, Is.EqualTo(MemberError.AccountRequired));
        Assert.That(noActor.Error, Is.EqualTo(MemberError.ActorRequired));
        Assert.That(new[] { noCourse, noAccount, noActor }.Select(r => r.IsSuccess), Has.All.False);
        Assert.That(new[] { noCourse, noAccount, noActor }.Select(r => r.Value), Has.All.Null);
    }

    [Test]
    public void Enroll_rejects_unknown_role()
    {
        var result = CourseMember.Enroll(Course, Student, (MemberRole)42, Teacher, Now);

        Assert.That(result.IsSuccess, Is.False);
        Assert.That(result.Error, Is.EqualTo(MemberError.UnknownRole));
        Assert.That(result.Value, Is.Null);
    }

    [Test]
    public void Leave_keeps_the_record_and_marks_it_as_left()
    {
        var member = CourseMember.Enroll(Course, Student, MemberRole.Student, Teacher, Now).Value!;

        var left = member.Leave(Teacher, Now.AddDays(1));

        Assert.That(left.IsSuccess, Is.True);
        Assert.That(member.Status, Is.EqualTo(MemberStatus.Left));
        Assert.That(member.LeftAt, Is.EqualTo(Now.AddDays(1)));
        Assert.That(member.LeftBy, Is.EqualTo(Teacher));
        Assert.That(member.EnrolledBy, Is.EqualTo(Teacher));
    }

    [Test]
    public void Leave_twice_is_rejected_and_keeps_the_first_exit()
    {
        var member = CourseMember.Enroll(Course, Student, MemberRole.Student, Teacher, Now).Value!;
        member.Leave(Teacher, Now);

        var second = member.Leave(Student, Now.AddDays(1));

        Assert.That(second.IsSuccess, Is.False);
        Assert.That(second.Error, Is.EqualTo(MemberError.NotActive));
        Assert.That(member.LeftAt, Is.EqualTo(Now));
        Assert.That(member.LeftBy, Is.EqualTo(Teacher));
    }

    [Test]
    public void Leave_without_an_actor_is_rejected_and_membership_stays_active()
    {
        var member = CourseMember.Enroll(Course, Student, MemberRole.Student, Teacher, Now).Value!;

        var result = member.Leave(Guid.Empty, Now);

        Assert.That(result.Error, Is.EqualTo(MemberError.ActorRequired));
        Assert.That(member.Status, Is.EqualTo(MemberStatus.Active));
        Assert.That(member.LeftAt, Is.Null);
    }
}
