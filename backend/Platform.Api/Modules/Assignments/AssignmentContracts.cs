// ASN-05 TIM 13
using Platform.Assignments.Domain.Models;

namespace Platform.Api.Modules.Assignments;

// What the client gets for an assignment it may see. GroupId is not returned: the client only learns
// the scope, never which group an assignment belongs to.
public sealed record AssignmentResponse(
    Guid Id,
    string CourseId,
    string PublishedLabRevisionId,
    string Scope,
    DateTimeOffset? AvailableFromUtc,
    DateTimeOffset DueAtUtc,
    int MaxAttempts,
    string Status)
{
    public static AssignmentResponse From(Assignment assignment) => new(
        assignment.Id,
        assignment.CourseId,
        assignment.PublishedLabRevisionId,
        assignment.Scope.ToString(),
        assignment.AvailableFromUtc,
        assignment.DueAtUtc,
        assignment.MaxAttempts,
        assignment.Status.ToString());
}

// Stable error code without internal detail.
public sealed record AssignmentError(string Code);
