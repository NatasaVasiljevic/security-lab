using Platform.Assignments.Infrastructure;

namespace Platform.Tests.Assignments;

[TestFixture]
public sealed class InMemoryGroupMembershipTests
{
    private const string Course = "course-1";
    private const string Group = "group-a";
    private const string Student = "student-1";

    [Test]
    public async Task IsGroupMember_WhenStudentWasAddedToGroup_ReturnsTrue()
    {
        var membership = new InMemoryGroupMembership();
        membership.Add(Course, Group, Student);

        Assert.That(await membership.IsGroupMemberAsync(Student, Course, Group), Is.True);
    }

    [Test]
    public async Task IsGroupMember_ForAnotherGroupOnSameCourse_ReturnsFalse()
    {
        var membership = new InMemoryGroupMembership();
        membership.Add(Course, Group, Student);

        Assert.That(await membership.IsGroupMemberAsync(Student, Course, "group-b"), Is.False);
    }

    [Test]
    public async Task IsGroupMember_ForSameGroupOnAnotherCourse_ReturnsFalse()
    {
        var membership = new InMemoryGroupMembership();
        membership.Add(Course, Group, Student);

        Assert.That(await membership.IsGroupMemberAsync(Student, "course-2", Group), Is.False);
    }

    [Test]
    public async Task IsGroupMember_ForAnotherStudent_ReturnsFalse()
    {
        var membership = new InMemoryGroupMembership();
        membership.Add(Course, Group, Student);

        Assert.That(await membership.IsGroupMemberAsync("student-2", Course, Group), Is.False);
    }

    [TestCase(null, Course, Group)]
    [TestCase(Student, "", Group)]
    [TestCase(Student, Course, " ")]
    public async Task IsGroupMember_WithMissingValue_ReturnsFalse(
        string? studentId,
        string courseId,
        string groupId)
    {
        var membership = new InMemoryGroupMembership();

        Assert.That(
            await membership.IsGroupMemberAsync(studentId!, courseId, groupId),
            Is.False);
    }

    [TestCase("", Group, Student, GroupMembershipResult.InvalidCourseId)]
    [TestCase(Course, " ", Student, GroupMembershipResult.InvalidGroupId)]
    [TestCase(Course, Group, "", GroupMembershipResult.InvalidStudentId)]
    [TestCase(Course, Group, "student 1", GroupMembershipResult.InvalidStudentId)]
    [TestCase(Course, Group, "student-1\n", GroupMembershipResult.InvalidStudentId)]
    public async Task Add_WithInvalidValue_ReturnsErrorAndAddsNothing(
        string courseId,
        string groupId,
        string studentId,
        string expectedError)
    {
        var membership = new InMemoryGroupMembership();

        var result = membership.Add(courseId, groupId, studentId);

        Assert.That(result.IsSuccess, Is.False);
        Assert.That(result.ErrorCode, Is.EqualTo(expectedError));
        Assert.That(await membership.IsGroupMemberAsync(studentId, courseId, groupId), Is.False);
    }

    [Test]
    public async Task Remove_WhenStudentIsMember_NextCheckReturnsFalse()
    {
        var membership = new InMemoryGroupMembership();
        membership.Add(Course, Group, Student);

        var removed = membership.Remove(Course, Group, Student);

        Assert.That(removed.IsSuccess, Is.True);
        Assert.That(await membership.IsGroupMemberAsync(Student, Course, Group), Is.False);
    }

    [TestCase(Course, "group-b", Student)]
    [TestCase("course-2", Group, Student)]
    [TestCase(Course, Group, "student-2")]
    public async Task Remove_ForAnotherMembership_ReturnsNotFoundAndKeepsExistingOne(
        string courseId,
        string groupId,
        string studentId)
    {
        var membership = new InMemoryGroupMembership();
        membership.Add(Course, Group, Student);

        var removed = membership.Remove(courseId, groupId, studentId);

        Assert.That(removed.ErrorCode, Is.EqualTo(GroupMembershipResult.MembershipNotFound));
        Assert.That(await membership.IsGroupMemberAsync(Student, Course, Group), Is.True);
    }

    [TestCase("", Group, Student, GroupMembershipResult.InvalidCourseId)]
    [TestCase(Course, " ", Student, GroupMembershipResult.InvalidGroupId)]
    [TestCase(Course, Group, "student 1", GroupMembershipResult.InvalidStudentId)]
    public void Remove_WithInvalidValue_ReturnsError(
        string courseId,
        string groupId,
        string studentId,
        string expectedError)
    {
        var membership = new InMemoryGroupMembership();

        var result = membership.Remove(courseId, groupId, studentId);

        Assert.That(result.ErrorCode, Is.EqualTo(expectedError));
    }
}