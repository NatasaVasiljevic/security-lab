using Platform.SessionSecurity.Contracts;
using Platform.SessionSecurity.Domain;

// IDN-22 TIM 09
namespace Platform.Tests.SessionSecurity.TestDoubles;

/// <summary>
/// IDN-22 / #323: hand-written <see cref="ISearchLoginHistoryUseCase"/> that always refuses with one code, to check
/// how the controller maps a rejection that arrives as a value.
/// </summary>
internal sealed class RejectingLoginHistorySearch(string code) : ISearchLoginHistoryUseCase
{
    public ValueTask<LoginHistoryResult> SearchAsync(
        AuthenticatedSubject? subject,
        SearchLoginHistoryQuery? query,
        CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(LoginHistoryResult.Rejected(code));
}
