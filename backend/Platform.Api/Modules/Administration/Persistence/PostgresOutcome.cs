using Platform.Api.Modules.Access;

namespace Platform.Api.Modules.Administration.Persistence;

/// <summary>Translate PostgreSQL diagnostics at the storage boundary without exposing driver details.</summary>
internal static class PostgresOutcome
{
    internal static ValueTask<T> TranslateAsync<T>(Func<ValueTask<T>> operation, Func<T> unavailable,
        [System.Runtime.CompilerServices.CallerMemberName] string source = "")
        => CourseworkDependency.OrAsync(operation, unavailable, source);
}
