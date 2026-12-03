using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Platform.Identity.Persistence;

namespace Platform.Identity.Tests.Helpers;

public static class MigrationHistoryTestData
{
    public static async Task RemoveLatestAppliedMigrationRecordAsync(PlatformIdentityDbContext context)
    {
        var last = (await context.Database.GetAppliedMigrationsAsync()).Last();
        await context.Database.ExecuteSqlRawAsync(
            context.GetService<IHistoryRepository>().GetDeleteScript(last));
    }
}
