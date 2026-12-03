using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using Team21.Acc.Infrastructure.Courses.Data;
using Team21.Acc.Infrastructure.Groups.Fakes;

namespace Team21.Acc.Api.Groups;

/// <summary>
/// Standalone demo only. Seeds the demo courses and the ACC-06 demo data at startup when the
/// environment is Development AND <see cref="EnabledKey"/> is explicitly "true". Missing, false or
/// malformed configuration means off, and no other environment ever seeds, so a normal integrated
/// startup writes no demo rows. The check runs before any database service is resolved.
/// <para>
/// A database that is unreachable or not migrated is logged without the connection string and the
/// api starts anyway. A rejected course seed is logged and prevents dependent group seeding.
/// Cancellation and unexpected exceptions propagate.
/// </para>
/// </summary>
public sealed class DemoSeedHostedService : IHostedService
{
    /// <summary>Opt-in switch, for example the environment variable Team21__DemoSeed__Enabled=true.</summary>
    public const string EnabledKey = "Team21:DemoSeed:Enabled";

    private readonly IServiceScopeFactory _scopes;
    private readonly IHostEnvironment _environment;
    private readonly IConfiguration _configuration;
    private readonly ILogger<DemoSeedHostedService> _logger;

    public DemoSeedHostedService(
        IServiceScopeFactory scopes,
        IHostEnvironment environment,
        IConfiguration configuration,
        ILogger<DemoSeedHostedService> logger)
    {
        _scopes = scopes;
        _environment = environment;
        _configuration = configuration;
        _logger = logger;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (!IsEnabled(_environment, _configuration))
        {
            _logger.LogInformation("ACC-06 demo seed is off (Development and {Key}=true required)", EnabledKey);
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            using var scope = _scopes.CreateScope();
            var courses = scope.ServiceProvider.GetRequiredService<ICoursesDbContext>();
            var courseSeed = await CourseDevelopmentSeed.SeedAsync(courses, _environment.EnvironmentName, cancellationToken);
            if (courseSeed.IsFailure)
            {
                if (cancellationToken.IsCancellationRequested)
                    await Task.FromCanceled(cancellationToken);

                _logger.LogWarning("Demo group seeding skipped because course seeding failed ({ErrorType}).",
                    courseSeed.Error!.Type);
                return;
            }

            var seeder = scope.ServiceProvider.GetRequiredService<DemoGroupsSeeder>();

            if (await seeder.SeedAsync(cancellationToken))
                _logger.LogInformation("ACC-06 demo groups and materials seeded");
        }
        catch (Exception ex) when (IsDatabaseUnavailable(ex))
        {
            // Type and SQL state only: driver messages can carry host or user names
            _logger.LogWarning(
                "Demo seed skipped, database unavailable or not migrated ({ErrorType}, SQL state {SqlState})",
                ex.GetType().Name,
                FindPostgresState(ex) ?? "none");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Development only, and only on an explicit, well formed "true".</summary>
    public static bool IsEnabled(IHostEnvironment environment, IConfiguration configuration) =>
        environment.IsDevelopment()
        && bool.TryParse(configuration[EnabledKey], out var enabled)
        && enabled;

    // Only "no usable database": the server cannot be reached or the schema is not migrated. Integrity
    // violations (23xxx) and every other error propagate, so a defect is never hidden. EF wraps the
    // driver exception: DbUpdateException on save, InvalidOperationException ("transient failure") on connect.
    private static bool IsDatabaseUnavailable(Exception ex) =>
        (ex as NpgsqlException ?? ex.InnerException as NpgsqlException) switch
        {
            PostgresException postgres => IsUnavailableState(postgres.SqlState),
            NpgsqlException => true, // client side: connect, socket, timeout
            _ => false
        };

    private static bool IsUnavailableState(string sqlState) =>
        sqlState.StartsWith("08", StringComparison.Ordinal)    // connection exception
        || sqlState.StartsWith("28", StringComparison.Ordinal) // invalid authorization
        || sqlState is PostgresErrorCodes.InvalidCatalogName   // 3D000 database missing
            or PostgresErrorCodes.InvalidSchemaName            // 3F000 schema missing
            or PostgresErrorCodes.UndefinedTable               // 42P01 not migrated
            or PostgresErrorCodes.CannotConnectNow;            // 57P03 server starting

    private static string? FindPostgresState(Exception ex) =>
        (ex as PostgresException ?? ex.InnerException as PostgresException)?.SqlState;
}
