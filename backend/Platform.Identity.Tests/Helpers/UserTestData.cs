using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Credentials;
using Platform.Identity.Persistence;

namespace Platform.Identity.Tests.Helpers;

public static class UserTestData
{
    public static async Task<UserAccount> AddAsync(
        CustomWebApplicationFactory<Program> factory,
        string email,
        string password,
        AccountStatus status = AccountStatus.Active,
        AccountRole role = AccountRole.Student,
        CancellationToken ct = default)
    {
        using var scope = factory.Services.CreateScope();
        var passwordHasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
        var db = scope.ServiceProvider.GetRequiredService<PlatformIdentityDbContext>();

        var user = new UserAccount(Guid.NewGuid(), email, status, role);
        user.SetPasswordHash(passwordHasher.Hash(password));

        db.Accounts.Add(user);
        await db.SaveChangesAsync(ct);

        return user;
    }

    public static async Task<int> CountByEmailAsync(
        CustomWebApplicationFactory<Program> factory,
        string email)
    {
        using var scope = factory.Services.CreateScope();

        var db = scope.ServiceProvider
            .GetRequiredService<PlatformIdentityDbContext>();

        var normalized = Platform.Identity.Services.Credentials
            .CredentialVerifier.NormalizeEmail(email);

        return await db.Accounts.CountAsync(
            a => a.Email == normalized);
    }

    /// <summary>
    /// An administrator with a fixed id. The id has to be one of <c>Stub:AdminIds</c> of the host's configuration,
    /// so the administration endpoints accept the session created for it.
    /// </summary>
    public static async Task<UserAccount> AddAdministratorAsync(
        CustomWebApplicationFactory<Program> factory,
        Guid id,
        string email,
        CancellationToken ct = default)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PlatformIdentityDbContext>();

        var admin = new UserAccount(id, email, AccountStatus.Active, AccountRole.Administrator);

        db.Accounts.Add(admin);
        await db.SaveChangesAsync(ct);

        return admin;
    }

    /// <summary>
    /// Sets the status of an existing account directly in the store, without the administration flow and its
    /// audit, the way a status change that committed elsewhere would leave it.
    /// </summary>
    public static async Task SetStatusAsync(
        CustomWebApplicationFactory<Program> factory,
        Guid id,
        AccountStatus status,
        CancellationToken ct = default)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PlatformIdentityDbContext>();

        var updated = await db.Accounts
            .Where(user => user.Id == id)
            .ExecuteUpdateAsync(set => set.SetProperty(user => user.Status, status), ct);

        if (updated != 1)
            throw new InvalidOperationException($"Account {id} does not exist.");
    }

    /// <summary>
    /// IDN-05: locks the account in the store until <paramref name="lockedFor"/> from now (15 minutes by default),
    /// without failed logins, so the per-IP login limiter plays no part in the arrangement.
    /// </summary>
    public static async Task LockAsync(
        CustomWebApplicationFactory<Program> factory,
        Guid id,
        int failedLogins = 0,
        TimeSpan? lockedFor = null,
        CancellationToken ct = default)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PlatformIdentityDbContext>();
        var lockoutEnd = DateTimeOffset.UtcNow + (lockedFor ?? TimeSpan.FromMinutes(15));

        var updated = await db.Accounts
            .Where(user => user.Id == id)
            .ExecuteUpdateAsync(set => set
                .SetProperty(user => user.LockoutEnd, lockoutEnd)
                .SetProperty(user => user.FailedLoginCount, failedLogins), ct);

        if (updated != 1)
            throw new InvalidOperationException($"Account {id} does not exist.");
    }

    /// <summary>
    /// IDN-05: replaces the stored password hash of an existing account as it is, without hashing or validating it,
    /// for tests that need a hash at another cost than the host's hasher, or a malformed one.
    /// </summary>
    public static async Task SetPasswordHashAsync(
        CustomWebApplicationFactory<Program> factory,
        Guid id,
        string passwordHash,
        CancellationToken ct = default)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PlatformIdentityDbContext>();

        var updated = await db.Accounts
            .Where(user => user.Id == id)
            .ExecuteUpdateAsync(set => set.SetProperty(user => user.PasswordHash, passwordHash), ct);

        if (updated != 1)
            throw new InvalidOperationException($"Account {id} does not exist.");
    }

    /// <summary>
    /// Sets the status and role of an existing account directly in the store, without the administration flow
    /// and its audit, for tests that need an account in a changed state.
    /// </summary>
    public static async Task SetStatusAndRoleAsync(
        CustomWebApplicationFactory<Program> factory,
        Guid id,
        AccountStatus status,
        AccountRole role,
        CancellationToken ct = default)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PlatformIdentityDbContext>();

        var updated = await db.Accounts
            .Where(user => user.Id == id)
            .ExecuteUpdateAsync(set => set
                .SetProperty(user => user.Status, status)
                .SetProperty(user => user.Role, role), ct);

        if (updated != 1)
            throw new InvalidOperationException($"Account {id} does not exist.");
    }

    public static async Task<UserAccount?> GetAsync(
        CustomWebApplicationFactory<Program> factory,
        Guid id,
        CancellationToken ct = default)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PlatformIdentityDbContext>();
        return await db.Accounts.FirstOrDefaultAsync(user => user.Id == id, ct);
    }

    public static async Task<UserAccount?> GetByEmailAsync(
        CustomWebApplicationFactory<Program> factory,
        string email,
        CancellationToken ct = default)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PlatformIdentityDbContext>();
        return await db.Accounts.FirstOrDefaultAsync(user => user.Email == email, ct);
    }
}