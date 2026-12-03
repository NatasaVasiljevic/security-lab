using Platform.AssignmentOverview.Contracts;
using Platform.AssignmentOverview.Domain;

namespace Platform.AssignmentOverview.Infrastructure;

// ASN-02/ASN-07: izvan Developmenta upisi, dodele, preduslovi i pokušaji još nisu povezani.
// Vraćamo ishod "nedostupno" umesto izmišljenih podataka ili izuzetka.
public sealed class UnavailableMyAssignmentsService : IMyAssignmentsService
{
    public ValueTask<OverviewResult<IReadOnlyList<StudentAssignmentView>>> GetForStudentAsync(
        string studentId,
        CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(OverviewResult<IReadOnlyList<StudentAssignmentView>>.Unavailable(
            "IStudentCourseReader/IAssignmentRepository"));
}

public sealed class UnavailableAssignmentLockService : IAssignmentLockService
{
    public ValueTask<OverviewResult<IReadOnlyDictionary<Guid, AssignmentLockStatus>>> GetLockStatusesAsync(
        string studentId,
        IReadOnlyList<StudentAssignmentView> assignments,
        CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(OverviewResult<IReadOnlyDictionary<Guid, AssignmentLockStatus>>.Unavailable(
            "IAssignmentPrerequisiteStore/IAttemptOutcomeReader"));
}
