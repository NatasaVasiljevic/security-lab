using Microsoft.EntityFrameworkCore;
using Platform.Identity.Persistence;

namespace Platform.Identity.Tests.Helpers;

public static class BackupCodeConcurrencyTestData
{
    public static async Task<bool> WaitForBlockedRequestAsync(
        PlatformIdentityDbContext observer,
        int blockedProcessId,
        int blockingProcessId,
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

            bool blocked = await observer.Database
                .SqlQuery<bool>(
                    $"""
                    SELECT EXISTS (
                        SELECT 1
                        FROM pg_stat_activity
                        WHERE pid = {blockedProcessId}
                          AND wait_event_type = 'Lock'
                          AND {blockingProcessId} =
                              ANY(pg_blocking_pids(pid))
                    ) AS "Value"
                    """)
                .SingleAsync(cancellationToken);

            if (blocked)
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