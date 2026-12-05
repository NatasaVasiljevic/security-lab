using Microsoft.EntityFrameworkCore;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.PasswordReset;

namespace Platform.Identity.Persistence.PasswordReset;

internal sealed class EfPasswordResetAccountReader(
    PlatformIdentityDbContext dbContext)
    : IPasswordResetAccountReader
{
    public async Task<Guid> FindActiveAccountIdAsync(
        string normalizedEmail,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(normalizedEmail))
        {
            return Guid.Empty;
        }

        List<Guid> accountIds = await dbContext.Accounts
            .AsNoTracking()
            .Where(account =>
                account.Email == normalizedEmail &&
                account.Status == AccountStatus.Active)
            .Select(account => account.Id)
            .Take(2)
            .ToListAsync(cancellationToken);

        return accountIds.Count == 1
            ? accountIds[0]
            : Guid.Empty;
    }
}
