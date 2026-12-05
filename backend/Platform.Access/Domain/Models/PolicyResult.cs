using Platform.Access.Domain.Enums;

namespace Platform.Access.Domain.Models;

public sealed record PolicyResult(
    PolicyOutcome Outcome,
    AccessDenialReason Reason,
    DecisionTrace Trace)
{
    public Guid? GrantId { get; init; }

    public Guid? CourseId { get; init; }
}
