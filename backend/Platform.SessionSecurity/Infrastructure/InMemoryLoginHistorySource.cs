using Platform.SessionSecurity.Contracts;
using Platform.SessionSecurity.Domain;

// IDN-22 TIM 09
namespace Platform.SessionSecurity.Infrastructure;

/// <summary>
/// IDN-22: in-memory <see cref="ILoginHistorySource"/> for tests and the KT1 demo. It holds an
/// immutable snapshot of synthetic events. Like a database query, it filters by subject, time
/// range (both bounds inclusive) and outcome, orders newest first (stable) and returns one page.
/// #323: built through <see cref="Create"/>; every failure is a result.
/// </summary>
public sealed class InMemoryLoginHistorySource : ILoginHistorySource
{
    private readonly IReadOnlyList<LoginEvent> _events;

    private InMemoryLoginHistorySource(IReadOnlyList<LoginEvent> events)
    {
        _events = events;
    }

    /// <summary>A source without events.</summary>
    public static InMemoryLoginHistorySource Empty { get; } = new([]);

    /// <summary>
    /// A source over a snapshot of <paramref name="events"/>. A missing list or a missing event gives
    /// <see cref="LoginHistoryCodes.InvalidRequest"/>.
    /// </summary>
    public static Result<InMemoryLoginHistorySource> Create(IEnumerable<LoginEvent?>? events)
    {
        if (events is null)
        {
            return Result<InMemoryLoginHistorySource>.Fail(LoginHistoryCodes.InvalidRequest);
        }

        var snapshot = events.ToArray();
        if (snapshot.Any(loginEvent => loginEvent is null))
        {
            return Result<InMemoryLoginHistorySource>.Fail(LoginHistoryCodes.InvalidRequest);
        }

        return Result<InMemoryLoginHistorySource>.Ok(new InMemoryLoginHistorySource(snapshot!));
    }

    public ValueTask<Result<IReadOnlyList<LoginEvent>>> FindAsync(
        string subjectId,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        LoginOutcomeFilter? outcome,
        int skip,
        int take,
        CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return ValueTask.FromResult(Result<IReadOnlyList<LoginEvent>>.Fail(LoginHistoryCodes.Cancelled));
        }

        if (string.IsNullOrWhiteSpace(subjectId) || skip < 0 || take < 0)
        {
            return ValueTask.FromResult(Result<IReadOnlyList<LoginEvent>>.Fail(LoginHistoryCodes.InvalidRequest));
        }

        IReadOnlyList<LoginEvent> page = _events
            .Where(loginEvent => string.Equals(loginEvent.SubjectId, subjectId, StringComparison.Ordinal))
            .Where(loginEvent => loginEvent.OccurredAt >= fromUtc && loginEvent.OccurredAt <= toUtc)
            .Where(loginEvent => MatchesOutcome(loginEvent, outcome))
            .OrderByDescending(loginEvent => loginEvent.OccurredAt)
            .Skip(skip)
            .Take(take)
            .ToArray();

        return ValueTask.FromResult(Result<IReadOnlyList<LoginEvent>>.Ok(page));
    }

    private static bool MatchesOutcome(LoginEvent loginEvent, LoginOutcomeFilter? outcome) => outcome switch
    {
        null => true,
        LoginOutcomeFilter.Succeeded => loginEvent.Succeeded,
        LoginOutcomeFilter.Failed => !loginEvent.Succeeded,
        _ => false,
    };
}
