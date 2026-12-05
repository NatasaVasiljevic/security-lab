using System.Data.Common;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Platform.Audit.Composition;
using Platform.Identity.Composition;
using Platform.Identity.Persistence;

namespace Platform.Identity.Development;

public static class DevelopmentDatabase
{
    private static readonly TimeSpan DatabaseTimeout = TimeSpan.FromSeconds(15);

    public static async Task<bool> IdentitySeedDatabaseReadyAsync(this WebApplication app, CancellationToken ct)
    {
        var connectionString = app.Configuration.GetConnectionString(IdentityModule.ConnectionStringName);
        if (string.IsNullOrWhiteSpace(connectionString))
            return false;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(DatabaseTimeout);
        try
        {
            await using var scope = app.Services.CreateAsyncScope();
            var services = scope.ServiceProvider;
            if (!(await services.GetRequiredService<PlatformIdentityDbContext>().Database.GetPendingMigrationsAsync(timeout.Token)).Any()
                && !(await services.GetRequiredService<AccountDbContext>().Database.GetPendingMigrationsAsync(timeout.Token)).Any()
                && !await AuditPersistenceExtensions.HasPendingAuditMigrationsAsync(connectionString, timeout.Token))
                return true;

            app.Logger.LogWarning("Development accounts were not seeded because Identity or Audit has pending migrations.");
        }
        catch (Exception ex) when (!ct.IsCancellationRequested
            && ex is DbException or TimeoutException or OperationCanceledException)
        {
            app.Logger.LogWarning("Development accounts were not seeded because migration readiness could not be checked ({ErrorType}).",
                ex.GetType().Name);
        }

        return false;
    }

    /// <summary>
    /// US-02: applies pending identity migrations when the API starts locally. Other environments never migrate
    /// on startup. Returns false when the database is not ready; the API still starts, as it does without a database.
    /// </summary>
    public static Task<bool> ApplyIdentityMigrationsAsync(this WebApplication app, CancellationToken ct = default) =>
        app.Services.ApplyIdentityMigrationsAsync(ct);

    /// <summary>
    /// The same for the services of a built host (environment, configuration and logging are read from them),
    /// so tests can run it on the host of <c>WebApplicationFactory</c>.
    /// </summary>
    public static async Task<bool> ApplyIdentityMigrationsAsync(this IServiceProvider services, CancellationToken ct = default)
    {
        var logger = services.GetRequiredService<ILoggerFactory>()
            .CreateLogger(nameof(DevelopmentDatabase));

        if (!DevelopmentAccountSeeder.IsDevelopmentEnvironment(services.GetRequiredService<IHostEnvironment>()))
        {
            logger.LogInformation("Identity migrations are skipped outside Development.");
            return false;
        }

        if (string.IsNullOrWhiteSpace(services.GetRequiredService<IConfiguration>()
                .GetConnectionString(IdentityModule.ConnectionStringName)))
        {
            logger.LogInformation(
                "Identity connection string is not set, migrations and development accounts are skipped. See docs/DEVELOPMENT.md.");
            return false;
        }

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(DatabaseTimeout);

            using var scope = services.CreateScope();
            var scoped = scope.ServiceProvider;
            // IDN-04: AspNetUsers is still used by IDN-04 and shares the identity schema and migration history table.
            await scoped.GetRequiredService<PlatformIdentityDbContext>().Database.MigrateAsync(timeout.Token);
            await scoped.GetRequiredService<AccountDbContext>().Database.MigrateAsync(timeout.Token);

            logger.LogInformation("Identity migrations are up to date.");
            return true;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(
                "Identity migrations were not applied: {Message} Is the database running? See docs/DEVELOPMENT.md.",
                ex.Message);
            return false;
        }
    }
}
