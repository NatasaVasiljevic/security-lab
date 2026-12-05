using Platform.Access.Contracts;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;

namespace Platform.Api.Security.IdentityAccess;

public sealed class PasswordChangeAccessPolicy : IAccessPolicy
{
    public string Id => IdentityAccessActions.PasswordChange;

    public string Version => "v1";

    public ValueTask<bool> EvaluateAsync(
        AccessRequest request,
        CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(
            request.Action == IdentityAccessActions.PasswordChange &&
            request.Resource is not { } &&
            request.Subject is { State: AccountState.Active } &&
            Guid.TryParse(request.Subject.Id, out Guid userId) &&
            userId != Guid.Empty);
}