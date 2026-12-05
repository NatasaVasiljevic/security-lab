using Microsoft.EntityFrameworkCore;
using Platform.Identity.Entities;
using Platform.Identity.Persistence;

namespace Platform.Identity.Tests.Helpers;

public static class PasswordResetCompletionConcurrencyTestData
{
    public static async Task<int> GetBackendProcessIdAsync(
        PlatformIdentityDbContext db,
        CancellationToken cancellationToken)
    {
        await db.Database.OpenConnectionAsync(
            cancellationToken);

        return await db.Database
            .SqlQueryRaw<int>(
                """
                SELECT pg_backend_pid() AS "Value"
                """)
            .SingleAsync(cancellationToken);
    }

    public static async Task<bool> LockAccountAsync(
        PlatformIdentityDbContext db,
        Guid accountId,
        CancellationToken cancellationToken)
    {
        List<UserAccount> accounts =
            await db.Accounts
                .FromSqlInterpolated(
                    $"""
                    SELECT *
                    FROM identity.accounts
                    WHERE id = {accountId}
                    FOR UPDATE
                    """)
                .AsNoTracking()
                .ToListAsync(cancellationToken);

        return accounts.Count == 1;
    }

    public static async Task<bool> WaitForBlockedRequestsAsync(
        PlatformIdentityDbContext observer,
        int firstProcessId,
        int secondProcessId,
        CancellationToken cancellationToken)
    {
        const int MaximumAttempts = 200;

        TimeSpan pollingInterval =
            TimeSpan.FromMilliseconds(50);

        for (int attempt = 0;
             attempt < MaximumAttempts;
             attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            int blockedProcesses =
                await observer.Database
                    .SqlQuery<int>(
                        $"""
                        SELECT COUNT(*)::integer AS "Value"
                        FROM pg_stat_activity
                        WHERE pid IN (
                            {firstProcessId},
                            {secondProcessId})
                          AND wait_event_type = 'Lock'
                        """)
                    .SingleAsync(cancellationToken);

            if (blockedProcesses == 2)
            {
                return true;
            }

            await Task.Delay(
                pollingInterval,
                cancellationToken);
        }

        return false;
    }
}
