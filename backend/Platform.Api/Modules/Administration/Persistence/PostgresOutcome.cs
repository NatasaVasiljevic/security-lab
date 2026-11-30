using Npgsql;

namespace Platform.Api.Modules.Administration.Persistence;

/// <summary>PostgreSQL and I/O errors are translated at the storage boundary.</summary>
internal static class PostgresOutcome
{
    internal static async ValueTask<T> TranslateAsync<T>(Func<ValueTask<T>> operation, Func<T> unavailable)
    {
        try { return await operation(); }
        catch (NpgsqlException) { return unavailable(); }
        catch (IOException) { return unavailable(); }
        catch (TimeoutException) { return unavailable(); }
    }
}
