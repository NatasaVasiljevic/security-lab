using Microsoft.EntityFrameworkCore;
using Npgsql;
using Platform.Identity.Persistence.Failures;

namespace Platform.Identity.Tests.Persistence.Failures;

/// <summary>
/// IDN-01 / IDN-08: the one rule for expected database failures. Programming errors and cancellation must never be
/// recognized, so they are not turned into an Unavailable result.
/// </summary>
[TestFixture]
[Category("IDN-01")]
[Category("IDN-08")]
public sealed class EfDatabaseFailureDetectorTests
{
    private static IEnumerable<TestCaseData> DatabaseFailures()
    {
        yield return new TestCaseData(new DbUpdateException("save failed")).SetName("IsDatabaseFailure_DbUpdateException_ReturnsTrue");
        yield return new TestCaseData(new NpgsqlException("connection lost")).SetName("IsDatabaseFailure_DbException_ReturnsTrue");
        yield return new TestCaseData(new InvalidOperationException("wrapped", new DbUpdateException("save failed")))
            .SetName("IsDatabaseFailure_InvalidOperationWrappingDbUpdateException_ReturnsTrue");
        yield return new TestCaseData(new InvalidOperationException("wrapped", new NpgsqlException("connection lost")))
            .SetName("IsDatabaseFailure_InvalidOperationWrappingDbException_ReturnsTrue");
    }

    private static IEnumerable<TestCaseData> OtherFailures()
    {
        yield return new TestCaseData(new InvalidOperationException("programming error"))
            .SetName("IsDatabaseFailure_PlainInvalidOperationException_ReturnsFalse");
        yield return new TestCaseData(new OperationCanceledException())
            .SetName("IsDatabaseFailure_OperationCanceledException_ReturnsFalse");
        yield return new TestCaseData(new ArgumentException("bad argument"))
            .SetName("IsDatabaseFailure_UnrelatedException_ReturnsFalse");
        yield return new TestCaseData(new InvalidOperationException("outer", new InvalidOperationException("inner", new DbUpdateException("deep"))))
            .SetName("IsDatabaseFailure_DbFailureWrappedTwice_ReturnsFalse");
    }

    [TestCaseSource(nameof(DatabaseFailures))]
    public void IsDatabaseFailure_ExpectedDatabaseFailure_ReturnsTrue(Exception exception)
    {
        // Arrange
        var detector = new EfDatabaseFailureDetector();

        // Act
        var recognized = detector.IsDatabaseFailure(exception);

        // Assert
        Assert.That(recognized, Is.True);
    }

    [TestCaseSource(nameof(OtherFailures))]
    public void IsDatabaseFailure_OtherException_ReturnsFalse(Exception exception)
    {
        // Arrange
        var detector = new EfDatabaseFailureDetector();

        // Act
        var recognized = detector.IsDatabaseFailure(exception);

        // Assert
        Assert.That(recognized, Is.False);
    }
}