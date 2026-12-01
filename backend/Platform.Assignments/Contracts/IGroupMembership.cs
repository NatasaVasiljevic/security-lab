namespace Platform.Assignments.Contracts;

/// <summary>
/// ASN-05 (Team 13): answers whether a student belongs to one group of one course.
/// <para>
/// Identifiers: in an integrated system <c>studentId</c>, <c>courseId</c> and <c>groupId</c> are GUIDs in the
/// lower-case "D" form (<c>Guid.ToString("D")</c>). The module stores and compares them as strings, so every
/// provider and every stored assignment must use that same form. The values come from the server session and
/// from the stored assignment, never from the request.
/// </para>
/// <para>
/// The answer says nothing about course enrollment; the caller checks it separately
/// (<see cref="ICourseEnrollmentCheck"/> or the start authorization).
/// </para>
/// </summary>
public interface IGroupMembership
{
    /// <summary>
    /// True only if the student is currently an active member of exactly this group on exactly this course.
    /// False for no membership and for a missing or unknown identifier. A membership that was removed is
    /// answered with false on the next call.
    /// </summary>
    /// <exception cref="OperationCanceledException">The call was cancelled; this is not an answer.</exception>
    /// <remarks>If the membership cannot be read, the implementation throws and the caller denies access.</remarks>
    ValueTask<bool> IsGroupMemberAsync(
        string studentId,
        string courseId,
        string groupId,
        CancellationToken cancellationToken = default);
}