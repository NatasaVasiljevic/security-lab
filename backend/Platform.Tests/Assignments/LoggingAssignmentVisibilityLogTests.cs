// ASN-05 TIM 13
using Microsoft.Extensions.Logging;
using Platform.Assignments.Infrastructure;

namespace Platform.Tests.Assignments;

[TestFixture]
public sealed class LoggingAssignmentVisibilityLogTests
{
    private static readonly Guid AssignmentId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    [Test]
    public async Task RecordHidden_WritesStudentAssignmentAndReasonCodeToLog()
    {
        var logger = new CapturingLogger();
        var log = new LoggingAssignmentVisibilityLog(logger);

        await log.RecordHiddenAsync("student-b", AssignmentId, "NotGroupMember");

        Assert.That(logger.Entries, Has.Count.EqualTo(1));
        var entry = logger.Entries[0];
        Assert.That(entry.Level, Is.EqualTo(LogLevel.Information));
        Assert.That(entry.Message, Does.Contain("student-b"));
        Assert.That(entry.Message, Does.Contain(AssignmentId.ToString()));
        Assert.That(entry.Message, Does.Contain("NotGroupMember"));
    }

    [Test]
    public async Task RecordHidden_KeepsValuesAsStructuredState_NotConcatenatedIntoTemplate()
    {
        var logger = new CapturingLogger();
        var log = new LoggingAssignmentVisibilityLog(logger);

        await log.RecordHiddenAsync("student-b", AssignmentId, "NotEnrolled");

        var state = logger.Entries[0].State.ToDictionary(p => p.Key, p => p.Value?.ToString());
        Assert.That(state["StudentId"], Is.EqualTo("student-b"));
        Assert.That(state["AssignmentId"], Is.EqualTo(AssignmentId.ToString()));
        Assert.That(state["ReasonCode"], Is.EqualTo("NotEnrolled"));
    }

    [Test]
    public async Task RecordHidden_WhenLoggerThrows_DoesNotThrow()
    {
        var log = new LoggingAssignmentVisibilityLog(new ThrowingLogger());

        Assert.DoesNotThrowAsync(async () => await log.RecordHiddenAsync("student-b", AssignmentId, "NotGroupMember"));
        await Task.CompletedTask;
    }

    [Test]
    public void RecordHidden_WhenCancelled_PassesCancellationOn()
    {
        var log = new LoggingAssignmentVisibilityLog(new CapturingLogger());
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.ThrowsAsync<OperationCanceledException>(
            async () => await log.RecordHiddenAsync("student-b", AssignmentId, "NotGroupMember", cts.Token));
    }

    [Test]
    public void Constructor_WithNullLogger_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => new LoggingAssignmentVisibilityLog(null!));
    }

    private sealed record Entry(LogLevel Level, string Message, IReadOnlyList<KeyValuePair<string, object?>> State);

    private sealed class CapturingLogger : ILogger<LoggingAssignmentVisibilityLog>
    {
        public List<Entry> Entries { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            var pairs = state is IEnumerable<KeyValuePair<string, object?>> kv
                ? kv.ToList()
                : new List<KeyValuePair<string, object?>>();
            Entries.Add(new Entry(logLevel, formatter(state, exception), pairs));
        }
    }

    private sealed class ThrowingLogger : ILogger<LoggingAssignmentVisibilityLog>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            throw new InvalidOperationException("logger failure");
    }
}
