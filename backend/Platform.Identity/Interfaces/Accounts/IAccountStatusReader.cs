using Platform.Identity.Models.Accounts;

namespace Platform.Identity.Interfaces.Accounts;

/// <summary>Current server-owned account state, independent of an issued session.</summary>
public interface IAccountStatusReader
{
    Task<AccountSnapshot?> FindAsync(Guid accountId, CancellationToken cancellationToken = default);
}
