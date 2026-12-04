using FluentResults;
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Platform.Api.Modules.Access;

/// <summary>Converts failed calls at the infrastructure boundary to redacted results.</summary>
internal static class CourseworkDependency
{
    private sealed record Context(ILogger? Logger, string Correlation);
    private sealed class Restore(Context? previous) : IDisposable
    {
        public void Dispose() => Current.Value = previous;
    }
    private static readonly AsyncLocal<Context?> Current = new();

    internal static IDisposable Observe(ILogger? logger, string correlation)
    {
        var previous = Current.Value;
        Current.Value = new(logger ?? previous?.Logger, correlation);
        return new Restore(previous);
    }

    private static Error Failure(string type, string operation)
    {
        var context = Current.Value;
        var correlation = context?.Correlation ?? Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N");
        if (context?.Logger is { } logger)
            logger.LogWarning("Coursework dependency failed in {Operation}. FailureType: {FailureType}. CorrelationId: {CorrelationId}",
                operation, type, correlation);
        else
            Console.Error.WriteLine($"Coursework dependency failed in {operation}. FailureType: {type}. CorrelationId: {correlation}");
        // Do not send the provider fault object, its message, stack, or payload to any sink.
        return new Error("Dependency unavailable.").WithMetadata("FailureType", type);
    }

    internal static void ReportDecisionFailure(string module, string correlation)
    {
        if (Current.Value?.Logger is { } logger)
            logger.LogWarning("{Module} central authorization could not complete. CorrelationId: {CorrelationId}",
                module, correlation);
        else
            Console.Error.WriteLine($"{module} central authorization could not complete. CorrelationId: {correlation}");
    }

    internal static Result<T> Read<T>(Func<T> read, [CallerMemberName] string operation = "")
        => Result.Try<T>(read, fault => Failure(fault.GetType().Name, operation));

    internal static ValueTask<Result<T>> ReadAsync<T>(Func<ValueTask<T>> read, [CallerMemberName] string operation = "")
        => Result.Try<T>(read, fault => Failure(fault.GetType().Name, operation));

    internal static ValueTask<Result> CompleteAsync(Func<ValueTask> run, [CallerMemberName] string operation = "")
        => Result.Try(run, fault => Failure(fault.GetType().Name, operation));

    internal static async ValueTask<T> OrAsync<T>(Func<ValueTask<T>> read, Func<T> unavailable, [CallerMemberName] string operation = "")
    {
        var result = await ReadAsync(read, operation);
        return result.IsSuccess ? result.ValueOrDefault! : unavailable();
    }
}
