using Platform.Access.Contracts;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;

// IDN-22 TIM 09
namespace Platform.Api.Modules.SessionSecurity.LoginHistory;

/// <summary>
/// IDN-22 / SEC-01: an active signed-in user may read their own login history. Same shape as
/// <c>SessionSelfServicePolicy</c>: the policy grants only <see cref="LoginHistoryAccessActions.Read"/>,
/// without a resource, to an active subject whose id is a non-empty Guid. Whose events are read is decided
/// by the controller from the server-side session, never from the request.
/// </summary>
internal sealed class LoginHistoryReadPolicy : IAccessPolicy
{
    public string Id => "identity.login_history.self";

    public string Version => "v1";

    public ValueTask<bool> EvaluateAsync(
        AccessRequest request,
        CancellationToken cancellationToken = default)
    {
        return ValueTask.FromResult(
            request.Action == LoginHistoryAccessActions.Read &&
            request.Resource is null &&
            request.Subject is { State: AccountState.Active } &&
            Guid.TryParse(request.Subject.Id, out var userId) && userId != Guid.Empty);
    }
}
