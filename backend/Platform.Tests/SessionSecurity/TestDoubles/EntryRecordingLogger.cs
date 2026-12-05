using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

// IDN-22 TIM 09
namespace Platform.Tests.SessionSecurity.TestDoubles;

/// <summary>
/// Records every log entry with its level, formatted message and the error object passed to the logger, so a test
/// can check that no SQL, connection detail or error object reaches the log (#326). Moq cannot proxy
/// <see cref="ILogger{TCategoryName}"/> of an internal category, hence this double.
/// </summary>
internal sealed class EntryRecordingLogger<T> : ILogger<T>
{
    private readonly ConcurrentQueue<(LogLevel Level, string Message, Exception? Error)> entries = new();

    public IReadOnlyList<(LogLevel Level, string Message, Exception? Error)> Entries => entries.ToArray();

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter) =>
        entries.Enqueue((logLevel, formatter(state, exception), exception));
}
