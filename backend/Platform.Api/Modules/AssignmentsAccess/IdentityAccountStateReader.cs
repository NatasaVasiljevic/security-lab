using Platform.Access.Domain.Enums;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Accounts;

namespace Platform.Api.Modules.AssignmentsAccess;

// ASN-04 / ASN-06 TIM 15
// Reads the account status from the Identity module through its public contract
// (IAccountStatusReader). It never exposes passwords, tokens or session identifiers.
public sealed class IdentityAccountStateReader(IAccountStatusReader accounts) : IAccountStateReader
{
    public async ValueTask<AccountState> GetStateAsync(
        Guid accountId,
        CancellationToken cancellationToken = default)
    {
        if (accountId == Guid.Empty)
        {
            return AccountState.Unknown;
        }

        var account = await accounts.FindAsync(accountId, cancellationToken).ConfigureAwait(false);

        return account?.Status switch
        {
            AccountStatus.Active => AccountState.Active,
            AccountStatus.Blocked => AccountState.Blocked,
            AccountStatus.Archived => AccountState.Archived,
            _ => AccountState.Unknown
        };
    }
}