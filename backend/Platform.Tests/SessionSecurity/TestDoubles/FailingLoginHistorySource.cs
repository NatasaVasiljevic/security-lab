using Platform.SessionSecurity.Contracts;
using Platform.SessionSecurity.Domain;

// IDN-22 TIM 09
namespace Platform.Tests.SessionSecurity.TestDoubles;

/// <summary>IDN-22: a source whose every read fails with <paramref name="code"/> (#323: a result, not an error).</summary>
internal sealed class FailingLoginHistorySource(string code) : ILoginHistorySource
{
    public ValueTask<Result<IReadOnlyList<LoginEvent>>> FindAsync(
        string subjectId,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        LoginOutcomeFilter? outcome,
        int skip,
        int take,
        CancellationToken cancellationToken = default)
        => ValueTask.FromResult(Result<IReadOnlyList<LoginEvent>>.Fail(code));
}
