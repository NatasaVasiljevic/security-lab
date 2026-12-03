using IdentityAccountStatus = Platform.Identity.Enums.AccountStatus;
using IdentityAccountStatusReader = Platform.Identity.Interfaces.Accounts.IAccountStatusReader;
using Team21AccountStatus = Team21.Acc.Core.Groups.Visibility.AccountStatus;
using Team21AccountStatusReader = Team21.Acc.Core.Groups.Visibility.Interfaces.IAccountStatusReader;

namespace Platform.Api.Modules.Team21.Integration;

internal sealed class SessionAccountStatusReader(IdentityAccountStatusReader identity) : Team21AccountStatusReader
{
    public async Task<Team21AccountStatus> GetStatusAsync(Guid accountId, CancellationToken ct = default)
    {
        if (ct.IsCancellationRequested)
            return await Task.FromCanceled<Team21AccountStatus>(ct);

        if (accountId == Guid.Empty)
            return Team21AccountStatus.Inactive;

        var account = await identity.FindAsync(accountId, ct);
        if (account is null || account.Id != accountId)
            return Team21AccountStatus.Inactive;

        // The Team 21 contract uses Inactive for archived or indeterminate accounts.
        return account.Status switch
        {
            IdentityAccountStatus.Active => Team21AccountStatus.Active,
            IdentityAccountStatus.Blocked => Team21AccountStatus.Blocked,
            _ => Team21AccountStatus.Inactive
        };
    }
}
