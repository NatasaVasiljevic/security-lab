using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OtpNet;
using Platform.Identity.Entities;
using Platform.Identity.Interfaces.Mfa;
using Platform.Identity.Persistence;

namespace Platform.Identity.Tests.Helpers;

public static class MfaTestData
{
    public static async Task<MfaCredentials> AddEnabledAsync(
        CustomWebApplicationFactory<Program> factory,
        Guid userId,
        string secret,
        long? lastTotpTimeStep = null,
        CancellationToken ct = default)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PlatformIdentityDbContext>();
        var protector = scope.ServiceProvider.GetRequiredService<ITotpSecretProtector>();
        var credentials = new MfaCredentials(userId)
        {
            MfaEnabled = true,
            TotpSecretCiphertext = protector.Protect(secret),
            TotpSecretKeyVersion = 1,
            LastTotpTimeStep = lastTotpTimeStep
        };

        db.MfaCredentials.Add(credentials);
        await db.SaveChangesAsync(ct);
        return credentials;
    }

    public static async Task<MfaCredentials> AddPendingAsync(
        CustomWebApplicationFactory<Program> factory,
        Guid userId,
        string secret,
        DateTimeOffset expiresAt,
        CancellationToken ct = default)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PlatformIdentityDbContext>();
        var protector = scope.ServiceProvider.GetRequiredService<ITotpSecretProtector>();
        var credentials = new MfaCredentials(userId)
        {
            PendingTotpSecretCiphertext = protector.Protect(secret),
            PendingTotpSecretKeyVersion = 1,
            PendingEnrollmentExpiresAt = expiresAt
        };

        db.MfaCredentials.Add(credentials);
        await db.SaveChangesAsync(ct);
        return credentials;
    }

    /// <summary>
    /// IDN-05 (#270): locks the second factor of an account with an MFA row until <paramref name="lockedFor"/> from
    /// now, with <paramref name="failedAttempts"/> stored as the counter. A negative <paramref name="lockedFor"/>
    /// gives a lockout that has already expired. No code is sent, so the MFA rate limit plays no part.
    /// </summary>
    public static async Task LockAsync(
        CustomWebApplicationFactory<Program> factory,
        Guid userId,
        int failedAttempts,
        TimeSpan lockedFor,
        CancellationToken ct = default)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PlatformIdentityDbContext>();
        var lockedUntil = DateTimeOffset.UtcNow + lockedFor;

        var updated = await db.MfaCredentials
            .Where(credentials => credentials.UserId == userId)
            .ExecuteUpdateAsync(set => set
                .SetProperty(credentials => credentials.MfaFailedAttempts, failedAttempts)
                .SetProperty(credentials => credentials.MfaLockedUntil, lockedUntil), ct);

        if (updated != 1)
            throw new InvalidOperationException($"Account {userId} has no MFA credentials.");
    }

    /// <summary>The TOTP code of the current 30-second step.</summary>
    public static string CurrentCode(string secret) =>
        new Totp(Base32Encoding.ToBytes(secret)).ComputeTotp(DateTime.UtcNow);

    /// <summary>The code of the next step; still accepted (clock drift tolerance) and newer than the current one.</summary>
    public static string NextCode(string secret) =>
        new Totp(Base32Encoding.ToBytes(secret)).ComputeTotp(DateTime.UtcNow.AddSeconds(30));

    /// <summary>A six-digit code that is valid in no step around now, so it is always refused.</summary>
    public static string WrongCode(string secret)
    {
        var totp = new Totp(Base32Encoding.ToBytes(secret));
        var valid = Enumerable.Range(-2, 5).Select(step => totp.ComputeTotp(DateTime.UtcNow.AddSeconds(30 * step)));
        return Enumerable.Range(0, 1_000_000).Select(n => n.ToString("D6")).First(code => !valid.Contains(code));
    }
}
