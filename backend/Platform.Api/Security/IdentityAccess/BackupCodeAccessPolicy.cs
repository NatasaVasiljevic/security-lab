using Platform.Access.Contracts;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;

namespace Platform.Api.Security.IdentityAccess;

public sealed class BackupCodeAccessPolicy : IAccessPolicy
{
    public string Id => "identity.mfa.backup.codes";

    public string Version => "v1";

    public ValueTask<bool> EvaluateAsync(
        AccessRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.Resource is { })
        {
            return ValueTask.FromResult(false);
        }

        bool allowed = request.Action switch
        {
            IdentityAccessActions.BackupCodeGenerate =>
                request.Subject is { State: AccountState.Active } &&
                Guid.TryParse(request.Subject.Id, out Guid userId) &&
                userId != Guid.Empty,

            IdentityAccessActions.BackupCodeVerify => true,

            _ => false
        };

        return ValueTask.FromResult(allowed);
    }
}