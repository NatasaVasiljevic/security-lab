// ASN-05 TIM 13
using Microsoft.Extensions.Logging;
using Platform.Assignments.Contracts;

namespace Platform.Assignments.Infrastructure;

// Writes the reason an assignment was hidden from a student's list to the server log.
// Only the student ID, assignment ID and reason code are written, as structured values (never
// concatenated into the message). The log is server-side only; nothing here is returned to the client,
// and recording never changes what the list contains. A failing logger must not break the list, so
// logger errors are swallowed; cancellation is passed on.
public sealed partial class LoggingAssignmentVisibilityLog : IAssignmentVisibilityLog
{
    private readonly ILogger<LoggingAssignmentVisibilityLog> _logger;

    public LoggingAssignmentVisibilityLog(ILogger<LoggingAssignmentVisibilityLog> logger)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public ValueTask RecordHiddenAsync(
        string studentId,
        Guid assignmentId,
        string reasonCode,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            LogHidden(_logger, studentId, assignmentId, reasonCode);
        }
        catch (Exception)
        {
            // Fail closed for the list means "hidden stays hidden"; a log failure must not reveal anything.
        }

        return ValueTask.CompletedTask;
    }

    [LoggerMessage(
        EventId = 5001,
        Level = LogLevel.Information,
        Message = "Assignment hidden from student. StudentId={StudentId} AssignmentId={AssignmentId} Reason={ReasonCode}")]
    private static partial void LogHidden(ILogger logger, string studentId, Guid assignmentId, string reasonCode);
}
