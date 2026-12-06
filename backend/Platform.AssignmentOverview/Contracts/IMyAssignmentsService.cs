using Platform.AssignmentOverview.Domain;

namespace Platform.AssignmentOverview.Contracts;

// ASN-02: ugovor za GET /api/me/assignments. studentId uvek dolazi iz sesije na serveru, nikad iz zahteva.
public interface IMyAssignmentsService
{
    ValueTask<OverviewResult<IReadOnlyList<StudentAssignmentView>>> GetForStudentAsync(
        string studentId,
        CancellationToken cancellationToken = default);
}
