using Platform.AssignmentOverview.Contracts;
using Platform.AssignmentOverview.Domain;
using Platform.AssignmentOverview.Prerequisites;
using Platform.Assignments.Domain.Models;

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

// ASN-07 TIM 16: izvan Developmenta još nema skladišta preduslova ni čitača ishoda pokušaja.
// Svaki start se odbija sa kontrolisanim razlogom (API 503), nikad se ne propušta (fail closed).
public sealed class UnavailablePrerequisiteGate : IAssignmentPrerequisiteGate
{
    public ValueTask<PrerequisiteCheckResult> CheckAsync(
        string studentId,
        Assignment assignment,
        CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(PrerequisiteCheckResult.Denied(PrerequisiteReasonCodes.Unavailable));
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

// Van Developmenta nazivi laboratorija nisu povezani: bez naziva, lista i dalje radi (labTitle je null).
public sealed class UnavailableLabTitleReader : ILabTitleReader
{
    public ValueTask<IReadOnlyDictionary<string, string>> GetTitlesAsync(
        IReadOnlyCollection<string> labRevisionIds,
        CancellationToken cancellationToken = default) =>
        ValueTask.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>());
}
