using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Api.Modules.Laboratories.Application;
using AccessDecision = Platform.Access.Contracts.IAccessDecision;

namespace Platform.Api.Modules.Competencies;

public sealed class CompetencyLinkAccess(
    ILaboratoryLookup laboratories,
    LaboratoryReadAccess readAccess,
    AccessDecision access)
{
    internal async Task<CompetencyOperationResult> AuthorizeAsync(
        Guid userId, Guid laboratoryId, bool edit, CancellationToken ct)
    {
        if (userId == Guid.Empty)
            return new(CompetencyOperationStatus.LaboratoryNotFound);
        if (laboratoryId == Guid.Empty)
            return new(CompetencyOperationStatus.InvalidLaboratoryId);

        var laboratory = await laboratories.GetByIdAsync(laboratoryId, ct);
        if (laboratory is null || laboratory.Id != laboratoryId || laboratory.CourseId == Guid.Empty)
            return new(CompetencyOperationStatus.LaboratoryNotFound);

        bool allowed = edit
            ? await CanManageAsync(userId, laboratoryId, ct)
            : (await readAccess.CheckAsync(laboratory, userId, ct)).Allowed;
        return allowed
            ? new(CompetencyOperationStatus.Ok) { LaboratoryTitle = laboratory.Title }
            : new(CompetencyOperationStatus.LaboratoryNotFound);
    }

    // The GET capability and each mutation evaluate the same ACC policy.
    internal async Task<bool> CanManageAsync(Guid userId, Guid laboratoryId, CancellationToken ct)
    {
        var decision = await access.DecideAsync(new AccessRequest(
            new SubjectRef(userId.ToString("D"), AccountState.Active),
            CompetencyLinkActions.Manage,
            new ResourceRef("laboratory", laboratoryId.ToString("D")),
            Guid.NewGuid().ToString("N")), ct);
        return decision.Outcome == AccessOutcome.Allow;
    }
}
