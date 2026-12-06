using Platform.AssignmentPrerequisites.Application;
using Platform.AssignmentPrerequisites.Contracts;
using Platform.AssignmentPrerequisites.Domain;

namespace Platform.Api.Modules.AssignmentPrerequisites;

public enum PrerequisiteManagementStatus
{
    Success = 1,
    InvalidInput = 2,
    AssignmentNotInCourse = 3,
    Duplicate = 4,
    WouldCreateCycle = 5,
    NotFound = 6,
    Unavailable = 7
}

public sealed record PrerequisiteListResult(
    PrerequisiteManagementStatus Status,
    IReadOnlyList<AssignmentPrerequisite> Prerequisites);

/// <summary>
/// ASN-07: upravljanje preduslovima jednog kursa. Pravo nastavnika je već provereno u Access-u;
/// ovde se proverava da obe dodele pripadaju kursu iz rute. Svaki ishod je vrednost, bez izuzetaka.
/// </summary>
public interface IPrerequisiteManagement
{
    ValueTask<PrerequisiteListResult> GetForCourseAsync(Guid courseId, CancellationToken cancellationToken);

    ValueTask<PrerequisiteManagementStatus> AddAsync(
        Guid courseId,
        Guid assignmentId,
        Guid requiredAssignmentId,
        CompletionRequirement completionRequirement,
        Guid teacherId,
        CancellationToken cancellationToken);

    ValueTask<PrerequisiteManagementStatus> RemoveAsync(
        Guid courseId,
        Guid assignmentId,
        Guid requiredAssignmentId,
        CancellationToken cancellationToken);
}

public sealed class PrerequisiteManagementService(
    AssignmentPrerequisiteCatalog catalog,
    IAssignmentPrerequisiteStore store) : IPrerequisiteManagement
{
    public async ValueTask<PrerequisiteListResult> GetForCourseAsync(Guid courseId, CancellationToken cancellationToken)
    {
        var prerequisites = await store.GetForCourseAsync(CourseKey(courseId), cancellationToken);
        return new PrerequisiteListResult(PrerequisiteManagementStatus.Success, prerequisites);
    }

    public async ValueTask<PrerequisiteManagementStatus> AddAsync(
        Guid courseId,
        Guid assignmentId,
        Guid requiredAssignmentId,
        CompletionRequirement completionRequirement,
        Guid teacherId,
        CancellationToken cancellationToken)
    {
        // Autor veze je nastavnik iz sesije; katalog proverava unos, isti kurs, duplikat i ciklus.
        var outcome = await catalog.AddAsync(
            new AddPrerequisiteRequest(
                CourseKey(courseId),
                assignmentId,
                requiredAssignmentId,
                completionRequirement,
                teacherId.ToString("D")),
            cancellationToken);

        return outcome switch
        {
            AddPrerequisiteOutcome.Added => PrerequisiteManagementStatus.Success,
            AddPrerequisiteOutcome.Duplicate => PrerequisiteManagementStatus.Duplicate,
            AddPrerequisiteOutcome.WouldCreateCycle => PrerequisiteManagementStatus.WouldCreateCycle,
            AddPrerequisiteOutcome.AssignmentNotInCourse => PrerequisiteManagementStatus.AssignmentNotInCourse,
            _ => PrerequisiteManagementStatus.InvalidInput
        };
    }

    public async ValueTask<PrerequisiteManagementStatus> RemoveAsync(
        Guid courseId,
        Guid assignmentId,
        Guid requiredAssignmentId,
        CancellationToken cancellationToken)
    {
        // Nastavnik sme da ukloni samo vezu svog kursa; veza drugog kursa izgleda kao nepostojeća.
        var existing = await catalog.GetForAssignmentAsync(assignmentId, cancellationToken);
        var belongsToCourse = existing.Any(p =>
            p.RequiredAssignmentId == requiredAssignmentId &&
            string.Equals(p.CourseId, CourseKey(courseId), StringComparison.Ordinal));

        if (!belongsToCourse)
        {
            return PrerequisiteManagementStatus.NotFound;
        }

        return await catalog.RemoveAsync(assignmentId, requiredAssignmentId, cancellationToken)
            ? PrerequisiteManagementStatus.Success
            : PrerequisiteManagementStatus.NotFound;
    }

    private static string CourseKey(Guid courseId) => courseId.ToString("D");
}

// Van Developmenta skladište preduslova i dodele nisu povezani: ishod "nedostupno", bez podataka.
public sealed class UnavailablePrerequisiteManagement : IPrerequisiteManagement
{
    public ValueTask<PrerequisiteListResult> GetForCourseAsync(Guid courseId, CancellationToken cancellationToken) =>
        ValueTask.FromResult(new PrerequisiteListResult(PrerequisiteManagementStatus.Unavailable, []));

    public ValueTask<PrerequisiteManagementStatus> AddAsync(
        Guid courseId,
        Guid assignmentId,
        Guid requiredAssignmentId,
        CompletionRequirement completionRequirement,
        Guid teacherId,
        CancellationToken cancellationToken) =>
        ValueTask.FromResult(PrerequisiteManagementStatus.Unavailable);

    public ValueTask<PrerequisiteManagementStatus> RemoveAsync(
        Guid courseId,
        Guid assignmentId,
        Guid requiredAssignmentId,
        CancellationToken cancellationToken) =>
        ValueTask.FromResult(PrerequisiteManagementStatus.Unavailable);
}
