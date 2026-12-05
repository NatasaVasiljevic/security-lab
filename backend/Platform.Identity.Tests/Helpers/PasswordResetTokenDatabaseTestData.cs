using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Platform.Identity.Persistence;

namespace Platform.Identity.Tests.Helpers;

public static class PasswordResetTokenDatabaseTestData
{
    public static async Task InsertRawAsync(
        CustomWebApplicationFactory<Program> factory,
        Guid id,
        Guid userId,
        string tokenHash,
        DateTimeOffset createdAt,
        DateTimeOffset expiresAt,
        bool isUsed,
        DateTimeOffset usedAt)
    {
        await using AsyncServiceScope scope =
            factory.Services.CreateAsyncScope();

        PlatformIdentityDbContext db =
            scope.ServiceProvider
                .GetRequiredService<PlatformIdentityDbContext>();

        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO identity.password_reset_tokens
                (id,
                 user_id,
                 token_hash,
                 created_at,
                 expires_at,
                 is_used,
                 used_at)
            VALUES
                ({id},
                 {userId},
                 {tokenHash},
                 {createdAt},
                 {expiresAt},
                 {isUsed},
                 {usedAt})
            """);
    }

    public static async Task<int> DeleteAccountAsync(
        CustomWebApplicationFactory<Program> factory,
        Guid userId)
    {
        await using AsyncServiceScope scope =
            factory.Services.CreateAsyncScope();

        PlatformIdentityDbContext db =
            scope.ServiceProvider
                .GetRequiredService<PlatformIdentityDbContext>();

        return await db.Accounts
            .Where(account => account.Id == userId)
            .ExecuteDeleteAsync();
    }
}