using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Persistence;
using Platform.Identity.Tests.Integration;
using Platform.Identity.Interfaces.Sessions;

namespace Platform.Identity.Tests.Helpers;

public static class SessionTestData
{
    public static async Task<List<Session>> GetForUserAsync(
        CustomWebApplicationFactory<Program> factory, Guid userId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PlatformIdentityDbContext>();
        return await db.Sessions.AsNoTracking().Where(session => session.UserId == userId).ToListAsync();
    }

    public static async Task<int> CountAsync(CustomWebApplicationFactory<Program> factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PlatformIdentityDbContext>();
        return await db.Sessions.CountAsync();
    }

    public static async Task<(string RawToken, Session Session)> CreateAsync(
        CustomWebApplicationFactory<Program> factory,
        Guid userId,
        AuthLevel level = AuthLevel.Active,
        TimeSpan? lifetime = null,
        CancellationToken ct = default)
    {
        using var scope = factory.Services.CreateScope();
        var sessions = scope.ServiceProvider.GetRequiredService<ISessionStore>();

        return await sessions.CreateAsync(
            userId,
            level,
            lifetime ?? TimeSpan.FromHours(8),
            ct);
    }

    public static async Task<Session?> GetAsync(
        CustomWebApplicationFactory<Program> factory,
        Guid id,
        CancellationToken ct = default)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PlatformIdentityDbContext>();
        return await db.Set<Session>().FirstOrDefaultAsync(session => session.Id == id, ct);
    }

    public static async Task<Session?> FindByTokenAsync(
        CustomWebApplicationFactory<Program> factory,
        string rawToken,
        CancellationToken ct = default)
    {
        using var scope = factory.Services.CreateScope();
        var sessions = scope.ServiceProvider.GetRequiredService<ISessionStore>();
        return await sessions.FindByTokenAsync(rawToken, ct);
    }

    /// <summary>US-14: moves the last request of a session into the past, to test the inactivity timeout.</summary>
    public static async Task SetLastActivityAsync(
        CustomWebApplicationFactory<Program> factory,
        Guid sessionId,
        DateTimeOffset lastActivityAt,
        CancellationToken ct = default)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PlatformIdentityDbContext>();
        var session = await db.Sessions.SingleAsync(value => value.Id == sessionId, ct);
        session.Touch(lastActivityAt);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>The statement of SessionManager.RevokeSession (IDN-07), committed at once on its own connection.</summary>
    public static async Task RevokeAsync(Guid sessionId)
    {
        await using var connection = new NpgsqlConnection(TestDatabaseFixture.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "UPDATE identity.sessions SET revoked_at = now() WHERE id = @id AND revoked_at IS NULL", connection);
        command.Parameters.AddWithValue("id", sessionId);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>
    /// Moves every session of the user back in time so that it expired a minute ago (created 6 minutes ago with a
    /// 5-minute lifetime), as if its <c>MfaPending</c> timeout had passed (US-14).
    /// </summary>
    public static async Task ExpireForUserAsync(CustomWebApplicationFactory<Program> factory, Guid userId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PlatformIdentityDbContext>();
        var createdAt = DateTimeOffset.UtcNow.AddMinutes(-6);
        await db.Sessions
            .Where(session => session.UserId == userId)
            .ExecuteUpdateAsync(set => set
                .SetProperty(session => session.CreatedAt, createdAt)
                .SetProperty(session => session.LastActivityAt, createdAt)
                .SetProperty(session => session.ExpiresAt, createdAt.AddMinutes(5)));
    }
}
