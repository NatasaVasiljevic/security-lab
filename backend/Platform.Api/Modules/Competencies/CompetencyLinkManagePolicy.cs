using Platform.Access.Contracts;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Api.Modules.Laboratories.Application;
using Platform.LabVisibility.Contracts;

namespace Platform.Api.Modules.Competencies;

public sealed class CompetencyLinkManagePolicy(
    Func<Guid, Guid, CancellationToken, ValueTask<bool>> isOwnerCourseTeacher) : IAccessPolicy
{
    public string Id => CompetencyLinkActions.Manage;
    public string Version => "1";

    public ValueTask<bool> EvaluateAsync(AccessRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.Action != CompetencyLinkActions.Manage ||
            request.Subject is not { State: AccountState.Active } subject ||
            !Guid.TryParse(subject.Id, out var userId) || userId == Guid.Empty ||
            request.Resource is not { Type: "laboratory" } resource ||
            !Guid.TryParse(resource.Id, out var laboratoryId) || laboratoryId == Guid.Empty)
            return ValueTask.FromResult(false);

        return isOwnerCourseTeacher(userId, laboratoryId, cancellationToken);
    }
}

internal sealed class CompetencyLinkOwnership(ILaboratoryLookup laboratories, ICourseMembership membership)
{
    public async ValueTask<bool> IsOwnerCourseTeacherAsync(Guid userId, Guid laboratoryId,
        CancellationToken cancellationToken)
    {
        var laboratory = await laboratories.GetByIdAsync(laboratoryId, cancellationToken);
        if (laboratory is null || laboratory.Id != laboratoryId ||
            laboratory.CourseId == Guid.Empty || laboratory.CreatedBy != userId)
            return false;

        var role = await membership.GetRoleAsync(laboratory.CourseId, userId, cancellationToken);
        return role == Platform.LabVisibility.Contracts.CourseRole.Teacher;
    }
}

