// ASN-05 TIM 13
using Platform.Assignments.Contracts;
using Platform.Assignments.Domain.Models;

namespace Platform.Assignments.Infrastructure;

// Development and test store only. Data is lost when the process stops; production never uses it
// (Program registers UnavailableAssignmentRepository there until a persistent store exists).
public sealed class InMemoryAssignmentRepository : IAssignmentRepository
{
    private readonly object _sync = new();
    private readonly List<Assignment> _assignments = new();

    public ValueTask<Assignment?> GetByIdAsync(Guid assignmentId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_sync)
        {
            return ValueTask.FromResult(_assignments.FirstOrDefault(a => a.Id == assignmentId));
        }
    }

    // Exact (ordinal) course match, stored order preserved.
    public ValueTask<IReadOnlyList<Assignment>> GetForCoursesAsync(
        IReadOnlyCollection<string> courseIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(courseIds);
        cancellationToken.ThrowIfCancellationRequested();

        var wanted = new HashSet<string>(courseIds, StringComparer.Ordinal);

        lock (_sync)
        {
            IReadOnlyList<Assignment> result = _assignments
                .Where(a => wanted.Contains(a.CourseId))
                .ToList();
            return ValueTask.FromResult(result);
        }
    }

    public ValueTask AddAsync(Assignment assignment, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(assignment);
        cancellationToken.ThrowIfCancellationRequested();

        lock (_sync)
        {
            if (_assignments.Any(a => a.Id == assignment.Id))
            {
                throw new InvalidOperationException("An assignment with this ID already exists.");
            }

            _assignments.Add(assignment);
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask UpdateAsync(Assignment assignment, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(assignment);
        cancellationToken.ThrowIfCancellationRequested();

        lock (_sync)
        {
            var index = _assignments.FindIndex(a => a.Id == assignment.Id);
            if (index < 0)
            {
                throw new InvalidOperationException("Assignment not found.");
            }

            _assignments[index] = assignment;
        }

        return ValueTask.CompletedTask;
    }
}
