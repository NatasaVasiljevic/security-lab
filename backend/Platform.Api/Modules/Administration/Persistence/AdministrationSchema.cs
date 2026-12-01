using Npgsql;

namespace Platform.Api.Modules.Administration.Persistence;

public enum AdministrationMaintenanceStatus { Unavailable, Completed, InvalidInput, MissingResource }

/// <summary>Explicit operator migration; never run implicitly on an HTTP request.</summary>
public static class AdministrationSchema
{
    public static ValueTask<AdministrationMaintenanceStatus> MigrateAsync(string connectionString, CancellationToken ct = default)
        => PostgresOutcome.TranslateAsync(() => MigrateCoreAsync(connectionString, ct), () => AdministrationMaintenanceStatus.Unavailable);

    private static async ValueTask<AdministrationMaintenanceStatus> MigrateCoreAsync(string connectionString, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        // Serialize migrations in this producer schema; do not lock another team's tables.
        await using (var guard = new NpgsqlCommand("SELECT pg_advisory_xact_lock(80408001)", connection, transaction))
            await guard.ExecuteNonQueryAsync(ct);
        foreach (var name in new[] { "001_administration.sql", "002_delivery_receipts.sql" })
        {
            await using var stream = typeof(AdministrationSchema).Assembly.GetManifestResourceStream(
                "Platform.Api.Modules.Administration.Persistence.Migrations." + name);
            if (stream is null) return AdministrationMaintenanceStatus.MissingResource;
            using var reader = new StreamReader(stream);
            await using var command = new NpgsqlCommand(await reader.ReadToEndAsync(ct), connection, transaction);
            await command.ExecuteNonQueryAsync(ct);
        }
        await transaction.CommitAsync(ct);
        return AdministrationMaintenanceStatus.Completed;
    }

    /// <summary>Operator only: the LOGIN role/secret must already exist outside source control.</summary>
    public static ValueTask<AdministrationMaintenanceStatus> GrantRuntimeRoleAsync(string connectionString, string role, CancellationToken ct = default)
        => PostgresOutcome.TranslateAsync(() => GrantRuntimeRoleCoreAsync(connectionString, role, ct), () => AdministrationMaintenanceStatus.Unavailable);

    private static async ValueTask<AdministrationMaintenanceStatus> GrantRuntimeRoleCoreAsync(string connectionString, string role, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(role)) return AdministrationMaintenanceStatus.InvalidInput;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await using var stream = typeof(AdministrationSchema).Assembly.GetManifestResourceStream(
            "Platform.Api.Modules.Administration.Persistence.runtime-permissions.sql");
        if (stream is null) return AdministrationMaintenanceStatus.MissingResource;
        using var reader = new StreamReader(stream);
        using var identifiers = new NpgsqlCommandBuilder();
        var sql = (await reader.ReadToEndAsync(ct)).Replace("__RUNTIME_ROLE__", identifiers.QuoteIdentifier(role), StringComparison.Ordinal);
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        await command.ExecuteNonQueryAsync(ct);
        await transaction.CommitAsync(ct);
        return AdministrationMaintenanceStatus.Completed;
    }
}
