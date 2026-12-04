namespace Platform.Laboratories.Infrastructure.Persistence;

public abstract record PersistenceResult<T>
{
    private PersistenceResult() { }

    public sealed record Success(T Value) : PersistenceResult<T>;
    public sealed record Failure : PersistenceResult<T>;
    public sealed record Canceled : PersistenceResult<T>;
}

/// <summary>Translates provider task completion into an explicit persistence result.</summary>
public static class PersistenceOperation
{
    public static async Task<PersistenceResult<T>> RunAsync<T>(
        Func<Task<T>> operation, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
            return new PersistenceResult<T>.Canceled();

        // Invoke inside an async method so synchronous provider failures are captured too.
        var pending = InvokeAsync(operation);
        // Suppression is supported on Task, rather than Task<T>. Read the value only on success.
        await ((Task)pending).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

        if (pending.IsCanceled)
            return new PersistenceResult<T>.Canceled();
        if (!pending.IsCompletedSuccessfully)
            return new PersistenceResult<T>.Failure();

        return new PersistenceResult<T>.Success(pending.Result);
    }

    private static async Task<T> InvokeAsync<T>(Func<Task<T>> operation) =>
        await operation().ConfigureAwait(false);
}
