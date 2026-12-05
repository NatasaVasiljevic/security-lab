namespace Platform.Assignments.Infrastructure;

// Outcome of changing a membership. An expected refusal is a returned value, not an exception.
public sealed record GroupMembershipResult
{
    public const string InvalidCourseId = "invalid_course_id";
    public const string InvalidGroupId = "invalid_group_id";
    public const string InvalidStudentId = "invalid_student_id";
    public const string MembershipNotFound = "membership_not_found";

    private GroupMembershipResult(string? errorCode) => ErrorCode = errorCode;

    public string? ErrorCode { get; }

    public bool IsSuccess => ErrorCode is null;

    public static GroupMembershipResult Success { get; } = new((string?)null);

    public static GroupMembershipResult Failure(string errorCode) => new(errorCode);
}
