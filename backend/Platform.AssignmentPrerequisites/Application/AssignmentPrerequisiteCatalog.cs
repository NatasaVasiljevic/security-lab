using Platform.AssignmentPrerequisites.Contracts;
using Platform.AssignmentPrerequisites.Domain;
using Platform.Assignments.Contracts;
using Platform.Assignments.Domain.Models;

namespace Platform.AssignmentPrerequisites.Application;

// ASN-07: unos nastavnika za novu vezu. CreatedById dolazi iz serverske sesije, ne iz tela zahteva.
public sealed record AddPrerequisiteRequest(
    string? CourseId,
    Guid AssignmentId,
    Guid RequiredAssignmentId,
    CompletionRequirement CompletionRequirement,
    string? CreatedById);

// ASN-07: dodavanje, čitanje i brisanje veza. Svaki ishod je vrednost; nijedna metoda ne baca izuzetak.
public sealed class AssignmentPrerequisiteCatalog
{
    private readonly IAssignmentPrerequisiteStore _store;
    private readonly IAssignmentRepository _assignments;
    private readonly TimeProvider _clock;

    public AssignmentPrerequisiteCatalog(
        IAssignmentPrerequisiteStore store,
        IAssignmentRepository assignments,
        TimeProvider clock)
    {
        _store = store;
        _assignments = assignments;
        _clock = clock;
    }

    public async ValueTask<AddPrerequisiteOutcome> AddAsync(
        AddPrerequisiteRequest? request,
        CancellationToken cancellationToken = default)
    {
        if (request is null)
        {
            return AddPrerequisiteOutcome.InvalidInput;
        }

        // 1. Validacija unosa (format kursa, prazni ID-jevi, zadatak sam sebi preduslov...).
        PrerequisiteResult created = AssignmentPrerequisite.Create(
            request.CourseId,
            request.AssignmentId,
            request.RequiredAssignmentId,
            request.CompletionRequirement,
            request.CreatedById,
            _clock.GetUtcNow());

        if (!created.IsSuccess)
        {
            return AddPrerequisiteOutcome.InvalidInput;
        }

        AssignmentPrerequisite candidate = created.Value;

        // 2. Oba zadatka moraju postojati i pripadati navedenom kursu.
        if (!await BelongsToCourseAsync(candidate.AssignmentId, candidate.CourseId, cancellationToken) ||
            !await BelongsToCourseAsync(candidate.RequiredAssignmentId, candidate.CourseId, cancellationToken))
        {
            return AddPrerequisiteOutcome.AssignmentNotInCourse;
        }

        // 3. Duplikat, ciklus i upis u jednom koraku u skladištu.
        return await _store.AddAsync(candidate, cancellationToken);
    }

    public async ValueTask<IReadOnlyList<AssignmentPrerequisite>> GetForAssignmentAsync(
        Guid assignmentId,
        CancellationToken cancellationToken = default)
    {
        if (assignmentId == Guid.Empty)
        {
            return [];
        }

        return await _store.GetForAssignmentAsync(assignmentId, cancellationToken);
    }

    public async ValueTask<bool> RemoveAsync(
        Guid assignmentId,
        Guid requiredAssignmentId,
        CancellationToken cancellationToken = default)
    {
        if (assignmentId == Guid.Empty || requiredAssignmentId == Guid.Empty)
        {
            return false;
        }

        return await _store.RemoveAsync(assignmentId, requiredAssignmentId, cancellationToken);
    }

    private async ValueTask<bool> BelongsToCourseAsync(
        Guid assignmentId,
        string courseId,
        CancellationToken cancellationToken)
    {
        Assignment? assignment = await _assignments.GetByIdAsync(assignmentId, cancellationToken);

        return assignment is not null &&
               string.Equals(assignment.CourseId, courseId, StringComparison.Ordinal);
    }
}
