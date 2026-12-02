using Platform.Access.Domain.Enums;
using Platform.Membership.Contracts;
using Platform.Membership.Infrastructure.Persistence;
using IdentityAccountStatus = Platform.Identity.Enums.AccountStatus;
using IdentityStatusReader = Platform.Identity.Interfaces.Accounts.IAccountStatusReader;

namespace Platform.Api.Modules.Membership;

/// <summary>
/// ACC-02: status naloga koji se upisuje citamo preko ugovora Identity modula (IDN-03),
/// iz istog izvora koji koristi prijava (identity.accounts). Scoped, jer Identity citac koristi DbContext.
/// Nepostojeci nalog je NotFound, pa upis ne prolazi (fail-closed).
/// Result pattern (#323): Identity citac pri padu baze pusta izuzetak biblioteke; ovaj adapter ga
/// hvata i vraca Unavailable, da MembershipService ne bi znao za izuzetke baze.
/// </summary>
public sealed class IdentityAccountStatusReader(IdentityStatusReader identity) : IAccountStatusReader
{
    public async ValueTask<ReadResult<AccountState>> GetStatusAsync(
        Guid accountId,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var account = await identity.FindAsync(accountId, cancellationToken);
            if (account is null)
            {
                return ReadResult<AccountState>.NotFound;
            }

            return ReadResult<AccountState>.Found(account.Status switch
            {
                IdentityAccountStatus.Active => AccountState.Active,
                IdentityAccountStatus.Blocked => AccountState.Blocked,
                _ => AccountState.Archived
            });
        }
        catch (Exception exception) when (DatabaseFailures.IsDatabaseFailure(exception))
        {
            // Otkazivanje (OperationCanceledException) se ne hvata.
            return ReadResult<AccountState>.Unavailable;
        }
    }
}