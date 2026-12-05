using Platform.Identity.Models.Accounts;

namespace Platform.Identity.Helpers.Accounts;

/// <summary>Observes account adapter completion without coupling Identity to Laboratories persistence.</summary>
internal static class AccountOperation
{
    public static async Task<AccountOperationResult<T>> RunAsync<T>(
        Func<Task<T>> operation, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
            return new AccountOperationResult<T>.Canceled();

        var pending = InvokeAsync(operation);
        await ((Task)pending).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        if (pending.IsCanceled)
            return new AccountOperationResult<T>.Canceled();
        if (!pending.IsCompletedSuccessfully)
            return new AccountOperationResult<T>.Failure();
        return new AccountOperationResult<T>.Success(pending.Result);
    }

    private static async Task<T> InvokeAsync<T>(Func<Task<T>> operation) =>
        await operation().ConfigureAwait(false);
}
