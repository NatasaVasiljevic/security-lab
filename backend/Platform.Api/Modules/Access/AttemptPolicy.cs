using Platform.Access.Contracts;
using Platform.Access.Domain.Constants;
using Platform.Access.Domain.Models;

namespace Platform.Api.Modules.Access;

/// <summary>Concrete ACC-04 policy, registered in the existing shared default-deny engine.</summary>
public sealed class AttemptPolicy(IAccountReader accounts, IMembershipReader memberships,
    IAttemptStore attempts) : IAccessPolicy
{
    public const string Read = "attempt.read";
    public const string Update = "attempt.draft.update";
    public string Id => "acc04.ownership";
    public string Version => "acc04:v3";

    public async ValueTask<bool> EvaluateAsync(AccessRequest request, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested) return await ValueTask.FromCanceled<bool>(cancellationToken);
        if (request.Subject is null || !Guid.TryParse(request.Subject.Id, out var actor) ||
            request.Resource?.Type != "attempt" || !Guid.TryParse(request.Resource.Id, out var id) ||
            request.Action is not (Read or Update)) return false;
        var a = await attempts.FindAttemptAsync(id, cancellationToken);
        return a is { Status: PortStatus.Ok, Value: not null } && a.Value.Id == id &&
            await CheckSnapshotAsync(actor, a.Value, request.Action, cancellationToken);
    }

    public async ValueTask<bool> CheckSnapshotAsync(Guid actor, AttemptSnapshot a, string action, CancellationToken ct = default)
    {
        var isReview = action == AccessActions.AttemptReadCourse.Id;
        if (actor == Guid.Empty || a.Id == Guid.Empty || a.OwnerId == Guid.Empty || a.CourseId == Guid.Empty ||
            a.Version < 1 || !Enum.IsDefined(a.State) || (!isReview && action is not (Read or Update))) return false;
        var account = await accounts.FindAccountAsync(actor, ct);
        if (account is not { Status: PortStatus.Ok, Value.IsActive: true } || account.Value.Id != actor) return false;
        var member = await memberships.FindMembershipAsync(actor, a.CourseId, ct);
        if (member is not { Status: PortStatus.Ok, Value.IsActive: true } || member.Value.AccountId != actor ||
            member.Value.CourseId != a.CourseId || !Enum.IsDefined(member.Value.Role)) return false;
        var role = member.Value.Role;
        if (isReview) return role == CourseRole.Teacher && a.State == AttemptState.AwaitingManualReview;
        return action == Update ? a.OwnerId == actor && role == CourseRole.Student && a.State == AttemptState.InProgress
            : a.OwnerId == actor || (role == CourseRole.Teacher && a.State != AttemptState.InProgress);
    }
}
