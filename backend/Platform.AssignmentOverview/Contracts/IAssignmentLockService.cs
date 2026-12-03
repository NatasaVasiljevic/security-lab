using Platform.AssignmentOverview.Domain;

namespace Platform.AssignmentOverview.Contracts;

// ASN-07: zaključanost dodela iz studentove liste.
public interface IAssignmentLockService
{
    ValueTask<OverviewResult<IReadOnlyDictionary<Guid, AssignmentLockStatus>>> GetLockStatusesAsync(
        string studentId,
        IReadOnlyList<StudentAssignmentView> assignments,
        CancellationToken cancellationToken = default);
}
