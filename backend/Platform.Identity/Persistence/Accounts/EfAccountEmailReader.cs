using Microsoft.EntityFrameworkCore;
using Platform.Identity.Interfaces.Accounts;

namespace Platform.Identity.Persistence.Accounts;

internal sealed class EfAccountEmailReader(PlatformIdentityDbContext db) : IAccountEmailReader
{
    public async Task<IReadOnlyDictionary<Guid, string>> FindEmailsAsync(IReadOnlyCollection<Guid> accountIds,
        CancellationToken cancellationToken = default)
    {
        var ids = accountIds.Where(id => id != Guid.Empty).Distinct().ToArray();
        if (ids.Length == 0)
            return new Dictionary<Guid, string>();
        return await db.Accounts.AsNoTracking().Where(account => ids.Contains(account.Id))
            .ToDictionaryAsync(account => account.Id, account => account.Email, cancellationToken);
    }
}
