// ASN-04 TIM 15 (member 1: attempt store), Development only, implemented by Team 16 with Team 15's consent
using Platform.Assignments.Contracts;

namespace Platform.Api.Modules.Assignments.Commands;

/// <summary>
/// Development-only <see cref="IAttemptStore"/> kept in memory, until member 1 adds the database store.
/// It keeps the port contract:
/// <list type="bullet">
/// <item>the limit check and the new attempt are one step under a lock, so two parallel requests cannot both
/// take the last slot (ASN-04: above <c>MaxAttempts</c> nothing is created);</item>
/// <item>the same request ID for the same student and assignment returns the same attempt and uses one slot only
/// (ATT-01, double click); the same key from another student or for another assignment never returns
/// someone else's attempt.</item>
/// </list>
/// Data is lost on restart. Outside Development the host keeps <see cref="UnavailableAttemptStore"/> (503).
/// </summary>
public sealed class DevelopmentAttemptStore : IAttemptStore
{
    private readonly Lock _gate = new();
    private readonly Dictionary<(Guid AssignmentId, string StudentId), int> _counts = [];
    private readonly Dictionary<(Guid AssignmentId, string StudentId, Guid RequestId), Guid> _byRequest = [];

    public ValueTask<Guid?> TryStartAsync(
        Guid assignmentId,
        string studentId,
        string publishedLabRevisionId,
        int maxAttempts,
        Guid requestId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            if (_byRequest.TryGetValue((assignmentId, studentId, requestId), out var existing))
            {
                return ValueTask.FromResult<Guid?>(existing);
            }

            var used = _counts.GetValueOrDefault((assignmentId, studentId));
            if (used >= maxAttempts)
            {
                return ValueTask.FromResult<Guid?>(null);
            }

            var attemptId = Guid.NewGuid();
            _counts[(assignmentId, studentId)] = used + 1;
            _byRequest[(assignmentId, studentId, requestId)] = attemptId;
            return ValueTask.FromResult<Guid?>(attemptId);
        }
    }

    public int CountFor(Guid assignmentId, string studentId)
    {
        lock (_gate)
        {
            return _counts.GetValueOrDefault((assignmentId, studentId));
        }
    }
}
