// ASN-05 TIM 13
using Platform.Assignments.Contracts;
using Platform.Assignments.Domain.Enums;
using Platform.Assignments.Domain.Models;
using Platform.Assignments.Domain.ValueObjects;

namespace Platform.Assignments.Application;

// Opens one assignment by ID for a student, under the same AssignmentGroupPolicy as the list.
// A missing assignment and a hidden one give the same answer (null), so a guessed ID reveals nothing.
// Visibility only: availability and the attempt limit are checked when an attempt is started.
public sealed class AssignmentLookupService
{
    private readonly IAssignmentRepository _assignmentRepository;
    private readonly ICourseEnrollmentCheck _enrollment;
    private readonly IGroupMembership _groupMembership;
    private readonly IAssignmentVisibilityLog _visibilityLog;

    public AssignmentLookupService(
        IAssignmentRepository assignmentRepository,
        ICourseEnrollmentCheck enrollment,
        IGroupMembership groupMembership,
        IAssignmentVisibilityLog visibilityLog)
    {
        _assignmentRepository = assignmentRepository;
        _enrollment = enrollment;
        _groupMembership = groupMembership;
        _visibilityLog = visibilityLog;
    }

    // studentId must come from the server session. assignmentId comes from the client and is not trusted.
    public async ValueTask<Assignment?> GetVisibleByIdAsync(
        Guid assignmentId,
        string studentId,
        CancellationToken cancellationToken = default)
    {
        if (assignmentId == Guid.Empty || !PrincipalId.IsValid(studentId))
        {
            return null;
        }

        var assignment = await _assignmentRepository.GetByIdAsync(assignmentId, cancellationToken);

        // The ID is compared again: an answer for another assignment is never returned.
        if (assignment is null || assignment.Id != assignmentId)
        {
            return null;
        }

        var decision = await DecideAsync(assignment, studentId, cancellationToken);

        if (decision.Allowed)
        {
            return assignment;
        }

        await RecordHiddenAsync(studentId, assignment.Id, decision.Code, cancellationToken);
        return null;
    }

    private async ValueTask<AssignmentGroupDecision> DecideAsync(
        Assignment assignment,
        string studentId,
        CancellationToken cancellationToken)
    {
        try
        {
            var isEnrolled = await _enrollment.IsActiveStudentAsync(
                studentId, assignment.CourseId, cancellationToken);

            // The course and the group always come from the stored assignment, never from the request.
            var isGroupMember = false;
            if (isEnrolled && assignment.Scope == AssignmentScope.Group)
            {
                isGroupMember = await _groupMembership.IsGroupMemberAsync(
                    studentId,
                    assignment.CourseId,
                    assignment.GroupId!,
                    cancellationToken);
            }

            return AssignmentGroupPolicy.DecideVisibility(
                assignment.Scope,
                isEnrolled,
                isGroupMember);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Fail closed, as in VisibleAssignmentsService.
            return new AssignmentGroupDecision(false, VisibleAssignmentsService.CheckFailedCode);
        }
    }

    private async ValueTask RecordHiddenAsync(
        string studentId,
        Guid assignmentId,
        string reasonCode,
        CancellationToken cancellationToken)
    {
        try
        {
            await _visibilityLog.RecordHiddenAsync(studentId, assignmentId, reasonCode, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // A failing log must not make a hidden assignment answer differently from a missing one.
        }
    }
}
