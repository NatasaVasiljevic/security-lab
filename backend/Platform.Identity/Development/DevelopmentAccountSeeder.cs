using System.Diagnostics.CodeAnalysis;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Platform.Identity.Composition;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Enums.Development;
using Platform.Identity.Interfaces;
using Platform.Identity.Interfaces.Credentials;
using Platform.Identity.Models.Development;
using Platform.Identity.Persistence;
using Platform.Identity.Services.Credentials;

namespace Platform.Identity.Development;

public static class DevelopmentAccountSeeder
{
    // Set as Seed__DevelopmentPassword in the local .env, see docs/DEVELOPMENT.md.
    public const string PasswordConfigKey = "Seed:DevelopmentPassword";

    // Must match Stub:AdminIds in appsettings.Development.json.
    public static readonly Guid AdminId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    public static IReadOnlyList<DevelopmentAccount> All { get; } =
    [
        new DevelopmentAccount(AdminId, "admin@example.com", AccountRole.Administrator, AccountStatus.Active),
        new DevelopmentAccount(Guid.Parse("22222222-2222-2222-2222-222222222222"), "student@example.com", AccountRole.Student, AccountStatus.Active),
        new DevelopmentAccount(Guid.Parse("44444444-4444-4444-4444-444444444444"), "teacher@example.com", AccountRole.Teacher, AccountStatus.Active),
        new DevelopmentAccount(Guid.Parse("55555555-5555-5555-5555-555555555555"), "blocked@example.com", AccountRole.Student, AccountStatus.Blocked)
    ];

    // BCrypt hashing of four accounts takes a few hundred milliseconds each.
    private static readonly TimeSpan DatabaseTimeout = TimeSpan.FromSeconds(15);

    public static Task SeedDevelopmentAccountsAsync(this WebApplication app, CancellationToken ct = default) =>
        app.Services.SeedDevelopmentAccountsAsync(ct);

    public static async Task SeedDevelopmentAccountsAsync(this IServiceProvider services, CancellationToken ct = default)
    {
        var logger = services.GetRequiredService<ILoggerFactory>()
            .CreateLogger(nameof(DevelopmentAccountSeeder));
        var environment = services.GetRequiredService<IHostEnvironment>();
        var configuration = services.GetRequiredService<IConfiguration>();

        if (!IsDevelopmentEnvironment(environment))
        {
            logger.LogInformation("Development accounts are skipped outside Development.");
            return;
        }

        if (string.IsNullOrWhiteSpace(configuration.GetConnectionString(IdentityModule.ConnectionStringName)))
        {
            logger.LogInformation("Identity connection string is not set, development accounts are skipped. See docs/DEVELOPMENT.md.");
            return;
        }

        var password = configuration[PasswordConfigKey];
        if (string.IsNullOrWhiteSpace(password))
        {
            logger.LogInformation(
                "{Key} is not set, development accounts are skipped. See docs/DEVELOPMENT.md.", PasswordConfigKey);
            return;
        }

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(DatabaseTimeout);
            using var scope = services.CreateScope();
            var context = scope.ServiceProvider.GetRequiredService<PlatformIdentityDbContext>();
            var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
            var result = await SeedAsync(context, hasher, password, environment, timeout.Token);

            switch (result.Outcome)
            {
                case SeedOutcome.Seeded:
                    logger.LogInformation(
                        "Development accounts: {Added} added, {Updated} updated, {PasswordsSet} passwords set, {Total} defined.",
                        result.Added, result.Updated, result.PasswordsSet, All.Count);
                    break;
                case SeedOutcome.NotDevelopment:
                    // The environment is checked above; this case is defensive.
                    logger.LogInformation("Development accounts are skipped outside Development.");
                    break;
                case SeedOutcome.MigrationsPending:
                    logger.LogWarning(
                        "Development accounts were not seeded ({Outcome}). Identity migrations are not applied. Start the API in Development or run scripts/reset-identity-db.ps1. See docs/DEVELOPMENT.md.",
                        result.Outcome);
                    break;
                case SeedOutcome.InvalidPassword:
                    logger.LogWarning(
                        "Development accounts were not seeded ({Outcome}). Set {Key} to a non-blank value of at most {MaxLength} characters. See docs/DEVELOPMENT.md.",
                        result.Outcome, PasswordConfigKey, CredentialVerifier.MaxPasswordLength);
                    break;
                // Guard against future SeedOutcome members.
                default:
                    logger.LogWarning(
                        "Development accounts were not seeded ({Outcome}). The outcome is not handled here. See docs/DEVELOPMENT.md.",
                        result.Outcome);
                    break;
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(
                "Development accounts were not seeded ({ExceptionType}). Is the database running and migrated? See docs/DEVELOPMENT.md.",
                ex.GetType().Name);
        }
    }

    public static async Task<SeedResult> SeedAsync(
        PlatformIdentityDbContext context,
        IPasswordHasher hasher,
        string? password,
        IHostEnvironment environment,
        CancellationToken ct = default)
    {
        if (!IsDevelopmentEnvironment(environment))
            return SeedResult.Failed(SeedOutcome.NotDevelopment);

        if (!IsValidPassword(password))
            return SeedResult.Failed(SeedOutcome.InvalidPassword);

        if ((await context.Database.GetPendingMigrationsAsync(ct)).Any())
            return SeedResult.Failed(SeedOutcome.MigrationsPending);

        var emails = All.Select(account => account.Email).ToArray();
        var accounts = await context.Accounts
            .Where(account => emails.Contains(account.Email))
            .ToDictionaryAsync(account => account.Email, StringComparer.Ordinal, ct);
        var added = 0;
        var updated = 0;
        var passwordsSet = 0;

        foreach (var definition in All)
        {
            if (!accounts.TryGetValue(definition.Email, out var account))
            {
                account = new UserAccount(definition.Id, definition.Email, definition.Status, definition.Role);
                context.Accounts.Add(account);
                accounts.Add(definition.Email, account);
                added++;
            }
            else if (account.Status != definition.Status || account.Role != definition.Role)
            {
                account.Status = definition.Status;
                account.Role = definition.Role;
                updated++;
            }

            // A missing hash, or a hash of another password after Seed__DevelopmentPassword was changed in .env.
            if (!hasher.Verify(password, account.PasswordHash))
            {
                account.SetPasswordHash(hasher.Hash(password));
                passwordsSet++;
            }
        }

        await context.SaveChangesAsync(ct);
        return new SeedResult(SeedOutcome.Seeded, added, updated, passwordsSet);
    }

    public static bool IsDevelopmentEnvironment(IHostEnvironment environment) => environment.IsDevelopment();

    private static bool IsValidPassword([NotNullWhen(true)] string? password) =>
        !string.IsNullOrWhiteSpace(password) && password.Length <= CredentialVerifier.MaxPasswordLength;
}
