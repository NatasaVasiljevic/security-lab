using Platform.Assignments.Contracts;
using Platform.Assignments.Domain.ValueObjects;

namespace Platform.Assignments.Infrastructure;

public sealed class InMemoryGroupMembership : IGroupMembership
{
    private readonly object _sync = new();
    private readonly HashSet<(string CourseId, string GroupId, string StudentId)> _members = new();

    public GroupMembershipResult Add(string courseId, string groupId, string studentId)
    {
        var validation = ValidateMembership(courseId, groupId, studentId);
        if (!validation.IsSuccess)
        {
            return validation;
        }

        lock (_sync)
        {
            _members.Add((courseId, groupId, studentId));
        }

        return GroupMembershipResult.Success;
    }

    // Removes exactly one membership; the next check already denies access.
    // The result tells invalid input apart from a membership that did not exist,
    // so a mistyped removal cannot look like a successful one.
    public GroupMembershipResult Remove(string courseId, string groupId, string studentId)
    {
        var validation = ValidateMembership(courseId, groupId, studentId);
        if (!validation.IsSuccess)
        {
            return validation;
        }

        lock (_sync)
        {
            return _members.Remove((courseId, groupId, studentId))
                ? GroupMembershipResult.Success
                : GroupMembershipResult.Failure(GroupMembershipResult.MembershipNotFound);
        }
    }

    public ValueTask<bool> IsGroupMemberAsync(
        string studentId,
        string courseId,
        string groupId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(studentId) ||
            string.IsNullOrWhiteSpace(courseId) ||
            string.IsNullOrWhiteSpace(groupId))
        {
            return ValueTask.FromResult(false);
        }

        lock (_sync)
        {
            return ValueTask.FromResult(_members.Contains((courseId, groupId, studentId)));
        }
    }

    private static GroupMembershipResult ValidateMembership(string courseId, string groupId, string studentId)
    {
        if (string.IsNullOrWhiteSpace(courseId))
        {
            return GroupMembershipResult.Failure(GroupMembershipResult.InvalidCourseId);
        }

        if (string.IsNullOrWhiteSpace(groupId))
        {
            return GroupMembershipResult.Failure(GroupMembershipResult.InvalidGroupId);
        }

        return PrincipalId.IsValid(studentId)
            ? GroupMembershipResult.Success
            : GroupMembershipResult.Failure(GroupMembershipResult.InvalidStudentId);
    }
}