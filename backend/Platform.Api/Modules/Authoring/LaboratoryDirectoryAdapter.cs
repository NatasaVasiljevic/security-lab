using Platform.Api.Modules.Laboratories.Application;
using Platform.Authoring.Application;
using Platform.LabVisibility.Contracts;

namespace Platform.Api.Modules.Authoring;

/// <summary>
/// Authoring's view of LAB (KT2): a draft's lab id must be the id of an existing laboratory the actor may author.
/// It reuses LAB's own rule (<see cref="LabRenamePolicy"/>: a teacher of the laboratory's course who created it), so
/// Authoring and LAB cannot disagree about who owns a laboratory. The course always comes from the stored laboratory.
/// </summary>
public sealed class LaboratoryDirectoryAdapter(ILaboratoryRepository laboratories, ICourseMembership membership) : ILaboratoryDirectory
{
    public async ValueTask<bool> CanAuthorAsync(Guid actorId, Guid labId, CancellationToken ct = default)
    {
        if (actorId == Guid.Empty || labId == Guid.Empty) return false;

        var laboratory = await laboratories.GetByIdAsync(labId, ct);
        if (laboratory is null) return false;

        var role = laboratory.CourseId == Guid.Empty
            ? CourseRole.None
            : await membership.GetRoleAsync(laboratory.CourseId, actorId, ct);

        return LabRenamePolicy.DecideRename(laboratory.CourseId, role, isCreator: laboratory.CreatedBy == actorId).Allowed;
    }
}
