using System.Data.Common;
using Microsoft.EntityFrameworkCore;

namespace Platform.Api.Modules.Laboratories.Application;

// Boundary for expected database failures in the team's HTTP/application operations.
internal static class LaboratoryStorageOperation
{
    public static async Task<T> RunAsync<T>(
        Func<Task<T>> operation,
        Func<T> unavailable,
        Func<T> cancelled,
        CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
            return cancelled();

        try
        {
            return await operation();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return cancelled();
        }
        catch (Exception exception) when (IsStorageFailure(exception))
        {
            return unavailable();
        }
    }

    private static bool IsStorageFailure(Exception exception) =>
        exception is DbException or DbUpdateException or TimeoutException ||
        (exception is InvalidOperationException && exception.InnerException is { } inner &&
            IsStorageFailure(inner));
}
