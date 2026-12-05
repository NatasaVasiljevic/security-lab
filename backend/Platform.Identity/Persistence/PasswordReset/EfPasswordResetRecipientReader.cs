using Microsoft.EntityFrameworkCore;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.PasswordReset;
using Platform.Identity.Models.PasswordReset;

namespace Platform.Identity.Persistence.PasswordReset;

internal sealed class EfPasswordResetRecipientReader(
    PlatformIdentityDbContext db)
    : IPasswordResetRecipientReader
{
    public async Task<PasswordResetRecipient> FindActiveRecipientAsync(
        Guid accountId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (accountId == Guid.Empty)
        {
            return PasswordResetRecipient.Unavailable();
        }

        List<PasswordResetRecipient> recipients =
            await db.Accounts
                .AsNoTracking()
                .Where(account =>
                    account.Id == accountId &&
                    account.Status == AccountStatus.Active)
                .Select(account =>
                    new PasswordResetRecipient(
                        true,
                        account.Id,
                        account.Email))
                .Take(2)
                .ToListAsync(cancellationToken);

        if (recipients.Count != 1)
        {
            return PasswordResetRecipient.Unavailable();
        }

        PasswordResetRecipient recipient = recipients[0];

        if (recipient.AccountId != accountId ||
            string.IsNullOrWhiteSpace(recipient.Email))
        {
            return PasswordResetRecipient.Unavailable();
        }

        return recipient;
    }
}
