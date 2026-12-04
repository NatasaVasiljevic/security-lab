namespace Platform.Identity.Interfaces.Failures;

/// <summary>
/// Recognizes expected database failures (connection, command or save errors), direct or wrapped once by the data
/// access library. Services use it to turn such failures into an Unavailable result without knowing which database
/// adapter is used. Programming errors and cancellation are never recognized as database failures.
/// </summary>
public interface IDatabaseFailureDetector
{
    bool IsDatabaseFailure(Exception exception);
}