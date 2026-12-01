using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Accounts;

namespace Platform.Api.Security.LabAccess;

public sealed class LabCaller(
    Platform.Identity.Interfaces.Sessions.IIdentityContext identityContext,
    IAccountStatusReader accounts)
{
    public async Task<SubjectRef?> GetSubjectAsync(
        CancellationToken cancellationToken = default)
    {
        var identity = identityContext.Current;

        if (identity is null ||
            !identity.IsAuthenticated ||
            identity.UserId is not Guid userId ||
            userId == Guid.Empty)
        {
            return null;
        }

        var account = await accounts.FindAsync(userId, cancellationToken);
        var state = AccountState.Blocked;

        if (account is not null)
        {
            if (account.Status == AccountStatus.Active)
            {
                state = AccountState.Active;
            }
            else if (account.Status == AccountStatus.Archived)
            {
                state = AccountState.Archived;
            }
        }

        return new SubjectRef(userId.ToString("D"), state);
    }
}