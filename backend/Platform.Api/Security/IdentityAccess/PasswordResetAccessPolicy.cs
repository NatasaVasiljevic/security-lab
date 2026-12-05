using Platform.Access.Contracts;
using Platform.Access.Domain.Models;

namespace Platform.Api.Security.IdentityAccess;

public sealed class PasswordResetAccessPolicy : IAccessPolicy
{
    public string Id => "identity.password.reset";

    public string Version => "v1";

    public ValueTask<bool> EvaluateAsync(
        AccessRequest request,
        CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(
            request.Action is
                IdentityAccessActions.PasswordResetRequest or
                IdentityAccessActions.PasswordResetComplete &&
            request.Resource is not { });
}