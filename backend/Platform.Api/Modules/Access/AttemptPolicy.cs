using Platform.Access.Contracts;
using Platform.Access.Domain.Models;

namespace Platform.Api.Modules.Access;

/// <summary>Concrete ACC-04 policy, registered in the existing shared default-deny engine.</summary>
public sealed class AttemptPolicy(IAccountReader accounts, IMembershipReader memberships,
    IAttemptStore attempts) : IAccessPolicy
{
    public const string Review = "attempt.read.course";
    public const string Read = "attempt.read";
    public const string Update = "attempt.draft.update";
    public string Id => "acc04.ownership";
    public const string PolicyVersion = "v5";
    public string Version => PolicyVersion;

    public async ValueTask<bool> EvaluateAsync(AccessRequest request, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested) return false;
        if (request.Subject is null || !Guid.TryParse(request.Subject.Id, out var actor) ||
            request.Resource?.Type != "attempt" || !Guid.TryParse(request.Resource.Id, out var id) ||
            request.Action is not (Read or Update)) return false;
        var a = await attempts.FindAttemptAsync(id, cancellationToken);
        return a is { Status: PortStatus.Ok, Value: not null } && a.Value.Id == id &&
            await CheckSnapshotAsync(actor, a.Value, request.Action, cancellationToken);
    }

    public async ValueTask<bool> CheckSnapshotAsync(Guid actor, AttemptSnapshot a, string action, CancellationToken ct = default)
    {
        if (actor == Guid.Empty || a.Id == Guid.Empty || a.OwnerId == Guid.Empty || a.CourseId == Guid.Empty ||
            a.Version < 1 || !Enum.IsDefined(a.State) || action is not (Read or Update or Review)) return false;
        var account = await accounts.FindAccountAsync(actor, ct);
        if (account is not { Status: PortStatus.Ok, Value.IsActive: true } || account.Value.Id != actor) return false;
        var member = await memberships.FindMembershipAsync(actor, a.CourseId, ct);
        if (member is not { Status: PortStatus.Ok, Value.IsActive: true } || member.Value.AccountId != actor ||
            member.Value.CourseId != a.CourseId || !Enum.IsDefined(member.Value.Role)) return false;
        var role = member.Value.Role;
        if (a.OwnerId == actor && role == CourseRole.Student && action != Review)
            return action == Read || a.State == AttemptState.InProgress;
        if (role != CourseRole.Teacher || action == Update || a.State != AttemptState.AwaitingManualReview)
            return false;

        // Teacher review is limited to attempts of students still enrolled in this course.
        var owner = await memberships.FindMembershipAsync(a.OwnerId, a.CourseId, ct);
        return !ct.IsCancellationRequested &&
            owner is { Status: PortStatus.Ok, Value: { IsActive: true, Role: CourseRole.Student } student } &&
            student.AccountId == a.OwnerId && student.CourseId == a.CourseId;
    }
}
