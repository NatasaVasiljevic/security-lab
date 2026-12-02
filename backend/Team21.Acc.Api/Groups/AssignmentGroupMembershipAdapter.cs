using Platform.Assignments.Contracts;
using Team21.Acc.Core.Groups;

namespace Team21.Acc.Api.Groups;

/// <summary>
/// Answers ASN-05's <see cref="IGroupMembership"/> from ACC-06's authoritative
/// <see cref="IGroupMembershipReader"/>: true only for an active membership of the student in exactly
/// that active group of exactly that course.
/// <para>
/// Identifiers: ASN passes strings, ACC-06 keys are GUIDs. Per the ASN-05 contract (IGroupMembership,
/// Team 13) ASN stores and sends ACC's ids as lower-case canonical GUID text ("D", 8-4-4-4-12 hex,
/// exactly 36 characters). Upper-case hex is accepted as well, as it names the same GUID. Anything else
/// (other GUID forms, padding, Guid.Empty) is not an ACC-06 id and is answered with false (fail closed).
/// </para>
/// <para>
/// Enrollment in the course is ASN's own check (ICourseEnrollmentCheck) and is not repeated here.
/// Reader failures and cancellation propagate; ASN's callers turn a failure into a denial.
/// </para>
/// </summary>
public sealed class AssignmentGroupMembershipAdapter : IGroupMembership
{
    private const string CanonicalGuidFormat = "D";
    private const int CanonicalGuidLength = 36;

    private readonly IGroupMembershipReader _groups;

    public AssignmentGroupMembershipAdapter(IGroupMembershipReader groups)
    {
        _groups = groups;
    }

    public async ValueTask<bool> IsGroupMemberAsync(
        string studentId,
        string courseId,
        string groupId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!TryParseId(studentId, out var student) ||
            !TryParseId(courseId, out var course) ||
            !TryParseId(groupId, out var group))
        {
            return false;
        }

        var memberships = await _groups.GroupsOfAsync(student, course, cancellationToken);

        // The course is checked again: an answer for another course never counts
        return memberships.Any(m => m.GroupId == group && m.CourseId == course);
    }

    // TryParseExact trims surrounding whitespace, so the exact length keeps " id " and "id\n" out:
    // ASN compares its ids as exact strings, a padded id is a different id there.
    private static bool TryParseId(string? value, out Guid id)
    {
        id = Guid.Empty;
        return value is { Length: CanonicalGuidLength }
            && Guid.TryParseExact(value, CanonicalGuidFormat, out id)
            && id != Guid.Empty;
    }
}
