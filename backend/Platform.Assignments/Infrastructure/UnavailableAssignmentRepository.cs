// ASN-05 TIM 13
using Platform.Assignments.Contracts;
using Platform.Assignments.Domain.Models;

namespace Platform.Assignments.Infrastructure;

public sealed class AssignmentStorageUnavailableException : InvalidOperationException
{
    public AssignmentStorageUnavailableException()
        : base("Assignment storage is not available.")
    {
    }
}

// Used outside Development until a persistent assignment store is registered.
// Fails closed: nothing is silently kept in memory and nothing is returned.
public sealed class UnavailableAssignmentRepository : IAssignmentRepository
{
    public ValueTask<Assignment?> GetByIdAsync(Guid assignmentId, CancellationToken cancellationToken = default) =>
        throw new AssignmentStorageUnavailableException();

    public ValueTask<IReadOnlyList<Assignment>> GetForCoursesAsync(
        IReadOnlyCollection<string> courseIds,
        CancellationToken cancellationToken = default) =>
        throw new AssignmentStorageUnavailableException();

    public ValueTask AddAsync(Assignment assignment, CancellationToken cancellationToken = default) =>
        throw new AssignmentStorageUnavailableException();

    public ValueTask UpdateAsync(Assignment assignment, CancellationToken cancellationToken = default) =>
        throw new AssignmentStorageUnavailableException();
}
