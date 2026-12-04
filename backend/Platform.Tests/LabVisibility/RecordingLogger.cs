using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace Platform.Tests.LabVisibility;

// AUT-04-15: beleži alarme (EventId, nivo, gotova poruka) da test proveri da je alarm podignut
// i da u poruci nema tajnog odgovora ni sadržaja laboratorije.
internal sealed class RecordingLogger<T> : ILogger<T>
{
    public ConcurrentQueue<(EventId EventId, LogLevel Level, string Message)> Entries { get; } = new();

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter) =>
        Entries.Enqueue((eventId, logLevel, formatter(state, exception)));
}
