using Team21.Acc.Core.Groups.Visibility;

namespace Team21.Acc.Infrastructure.Groups.Fakes;

/// <summary>
/// Development-only course memberships seeded with <see cref="DemoIds"/>.
/// </summary>
public sealed class FakeDirectory
{
    private readonly Dictionary<(Guid AccountId, Guid CourseId), CourseMembership> _memberships = new()
    {
        [(DemoIds.Teacher, DemoIds.ArchivedCourse)] = new(DemoIds.ArchivedCourse, CourseRole.Teacher, Active: true, CanReview: true),
        [(DemoIds.StudentA, DemoIds.ArchivedCourse)] = new(DemoIds.ArchivedCourse, CourseRole.Student, Active: true, CanReview: false),
        [(DemoIds.Teacher, DemoIds.Course)] = new(DemoIds.Course, CourseRole.Teacher, Active: true, CanReview: true),
        [(DemoIds.Assistant, DemoIds.Course)] = new(DemoIds.Course, CourseRole.Assistant, Active: true, CanReview: true),
        [(DemoIds.StudentA, DemoIds.Course)] = new(DemoIds.Course, CourseRole.Student, Active: true, CanReview: false),
        [(DemoIds.StudentB, DemoIds.Course)] = new(DemoIds.Course, CourseRole.Student, Active: true, CanReview: false),
        [(DemoIds.BlockedStudent, DemoIds.Course)] = new(DemoIds.Course, CourseRole.Student, Active: true, CanReview: false)
    };

    public CourseMembership? MembershipOf(Guid accountId, Guid courseId) =>
        _memberships.GetValueOrDefault((accountId, courseId));
}
