using Platform.AssignmentPrerequisites.Contracts;
using Platform.AssignmentPrerequisites.Domain;

namespace Platform.AssignmentPrerequisites.Infrastructure;

// ASN-07: skladište u memoriji za testove i Development podatke.
public sealed class InMemoryAssignmentPrerequisiteStore : IAssignmentPrerequisiteStore
{
    private readonly List<AssignmentPrerequisite> _rows = [];
    private readonly Lock _gate = new();

    public ValueTask<IReadOnlyList<AssignmentPrerequisite>> GetForCourseAsync(
        string courseId,
        CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            IReadOnlyList<AssignmentPrerequisite> result = _rows
                .Where(p => string.Equals(p.CourseId, courseId, StringComparison.Ordinal))
                .ToList();

            return ValueTask.FromResult(result);
        }
    }

    public ValueTask<IReadOnlyList<AssignmentPrerequisite>> GetForAssignmentAsync(
        Guid assignmentId,
        CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            IReadOnlyList<AssignmentPrerequisite> result = _rows
                .Where(p => p.AssignmentId == assignmentId)
                .ToList();

            return ValueTask.FromResult(result);
        }
    }

    public ValueTask<AddPrerequisiteOutcome> AddAsync(
        AssignmentPrerequisite prerequisite,
        CancellationToken cancellationToken = default)
    {
        // Ista pravila kao PostgreSQL store: provera i upis pod jednim zaključavanjem.
        lock (_gate)
        {
            if (_rows.Any(prerequisite.IsSameRelation))
            {
                return ValueTask.FromResult(AddPrerequisiteOutcome.Duplicate);
            }

            if (PrerequisiteGraph.WouldCreateCycle(_rows, prerequisite))
            {
                return ValueTask.FromResult(AddPrerequisiteOutcome.WouldCreateCycle);
            }

            _rows.Add(prerequisite);
            return ValueTask.FromResult(AddPrerequisiteOutcome.Added);
        }
    }

    public ValueTask<bool> RemoveAsync(
        Guid assignmentId,
        Guid requiredAssignmentId,
        CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            int removed = _rows.RemoveAll(p =>
                p.AssignmentId == assignmentId &&
                p.RequiredAssignmentId == requiredAssignmentId);

            return ValueTask.FromResult(removed > 0);
        }
    }
}
