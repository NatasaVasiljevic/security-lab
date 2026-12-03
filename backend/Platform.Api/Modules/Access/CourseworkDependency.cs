using FluentResults;

namespace Platform.Api.Modules.Access;

/// <summary>Converts failed calls at the infrastructure boundary to redacted results.</summary>
internal static class CourseworkDependency
{
    internal static Result<T> Read<T>(Func<T> read)
        => Result.Try<T>(read, _ => new Error("Dependency unavailable."));

    internal static ValueTask<Result<T>> ReadAsync<T>(Func<ValueTask<T>> read)
        => Result.Try<T>(read, _ => new Error("Dependency unavailable."));

    internal static ValueTask<Result> CompleteAsync(Func<ValueTask> run)
        => Result.Try(run, _ => new Error("Dependency unavailable."));

    internal static async ValueTask<T> OrAsync<T>(Func<ValueTask<T>> read, Func<T> unavailable)
    {
        var result = await ReadAsync(read);
        return result.IsSuccess ? result.ValueOrDefault! : unavailable();
    }
}
