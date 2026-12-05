using Platform.Assignments.Domain.Enums;
using Platform.Assignments.Domain.Results;
using Platform.Assignments.Domain.ValueObjects;

namespace Platform.Assignments.Domain.Models;

// ASN-06 TIM 15
// Individual deadline of one student for one assignment. It can only extend the deadline.
// It keeps the previous deadline and who changed it (ASN-19), and it is never edited in place:
// a further extension creates a new value that points back to the deadline it replaced.
// It is created only through Create, which returns a Result instead of throwing.
public sealed class StudentDeadlineOverride
{
    private StudentDeadlineOverride(
        Guid assignmentId,
        string studentId,
        DateTimeOffset dueAtUtc,
        DateTimeOffset previousDueAtUtc,
        string extendedById,
        DateTimeOffset extendedAtUtc)
    {
        AssignmentId = assignmentId;
        StudentId = studentId;
        DueAtUtc = dueAtUtc.ToUniversalTime();
        PreviousDueAtUtc = previousDueAtUtc.ToUniversalTime();
        ExtendedById = extendedById;
        ExtendedAtUtc = extendedAtUtc.ToUniversalTime();
    }

    public Guid AssignmentId { get; }

    public string StudentId { get; }

    public DateTimeOffset DueAtUtc { get; }

    public DateTimeOffset PreviousDueAtUtc { get; }

    public string ExtendedById { get; }

    public DateTimeOffset ExtendedAtUtc { get; }

    public static Result<StudentDeadlineOverride, OverrideCreationError> Create(
        Guid assignmentId,
        string studentId,
        DateTimeOffset dueAtUtc,
        DateTimeOffset previousDueAtUtc,
        string extendedById,
        DateTimeOffset extendedAtUtc)
    {
        if (assignmentId == Guid.Empty)
        {
            return Result<StudentDeadlineOverride, OverrideCreationError>.Fail(
                OverrideCreationError.InvalidAssignment);
        }

        if (!PrincipalId.IsValid(studentId))
        {
            return Result<StudentDeadlineOverride, OverrideCreationError>.Fail(
                OverrideCreationError.InvalidStudent);
        }

        if (!PrincipalId.IsValid(extendedById))
        {
            return Result<StudentDeadlineOverride, OverrideCreationError>.Fail(
                OverrideCreationError.InvalidExtender);
        }

        if (dueAtUtc <= previousDueAtUtc)
        {
            return Result<StudentDeadlineOverride, OverrideCreationError>.Fail(
                OverrideCreationError.InvalidDeadline);
        }

        return Result<StudentDeadlineOverride, OverrideCreationError>.Ok(
            new StudentDeadlineOverride(
                assignmentId,
                studentId,
                dueAtUtc,
                previousDueAtUtc,
                extendedById,
                extendedAtUtc));
    }
}
