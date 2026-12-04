using Platform.Access.Domain.Enums;
using Platform.Access.Contracts;

namespace Platform.Access.Application.Services;

internal static class AccessOperation
{
    public static async ValueTask<AccessResult<T>> RunAsync<T>(
        Func<CancellationToken, ValueTask<T>> operation,
        TimeSpan timeout,
        CancellationToken callerToken = default)
    {
        if (callerToken.IsCancellationRequested)
        {
            return Failed<T>(AccessErrorCode.Cancelled);
        }

        var operationCancellation = new CancellationTokenSource();
        using var deadlineCancellation = CancellationTokenSource.CreateLinkedTokenSource(callerToken);
        var deadline = Task.Delay(timeout, deadlineCancellation.Token);
        var cancelOperation = false;

        try
        {
            var task = operation(operationCancellation.Token).AsTask();
            var completed = await Task.WhenAny(task, deadline).ConfigureAwait(false);
            if (completed == deadline || callerToken.IsCancellationRequested)
            {
                cancelOperation = true;
                ObserveFault(task);
                return Failed<T>(callerToken.IsCancellationRequested ? AccessErrorCode.Cancelled : AccessErrorCode.Timeout);
            }

            if (!task.IsCompletedSuccessfully)
            {
                _ = task.Exception;
                return Failed<T>(AccessErrorCode.DependencyFailure);
            }

            return AccessResult<T>.Success(task.Result);
        }
        catch (Exception)
        {
            // Legacy implementations can throw before returning a Task.
            return Failed<T>(callerToken.IsCancellationRequested ? AccessErrorCode.Cancelled : AccessErrorCode.DependencyFailure);
        }
        finally
        {
            deadlineCancellation.Cancel();
            if (cancelOperation)
            {
                _ = operationCancellation.CancelAsync().ContinueWith(static (task, state) =>
                {
                    _ = task.Exception;
                    ((CancellationTokenSource)state!).Dispose();
                }, operationCancellation, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
            else
            {
                operationCancellation.Dispose();
            }
        }
    }

    public static async ValueTask<AccessResult<T>> ObserveAsync<T>(
        Func<ValueTask<T>> operation, CancellationToken callerToken)
    {
        if (callerToken.IsCancellationRequested)
        {
            return Failed<T>(AccessErrorCode.Cancelled);
        }

        try
        {
            return AccessResult<T>.Success(await operation().ConfigureAwait(false));
        }
        catch (Exception)
        {
            // Legacy implementations can fault either at invocation or while being awaited.
            return Failed<T>(callerToken.IsCancellationRequested ? AccessErrorCode.Cancelled : AccessErrorCode.DependencyFailure);
        }
    }

    private static AccessResult<T> Failed<T>(AccessErrorCode code) =>
        AccessResult<T>.Failure(new AccessError(code, "The Access operation did not complete successfully."));

    private static void ObserveFault(Task task) =>
        _ = task.ContinueWith(static completed => _ = completed.Exception, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
}
