using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Npgsql;
using Platform.Api.Modules.SessionSecurity.LoginHistory;
using Platform.Audit.Contracts;
using Platform.SessionSecurity.Domain;
using Platform.Tests.SessionSecurity.TestDoubles;

// IDN-22 TIM 09
namespace Platform.Tests.SessionSecurity.Api;

[TestFixture]
public sealed class AuditLoginHistorySourceTests
{
    private const string SubjectA = "a1a1a1a1-0000-0000-0000-000000000001";
    private const string SourceAddress = "203.0.113.42";

    private static readonly DateTimeOffset Now = new(2026, 11, 10, 9, 0, 0, TimeSpan.Zero);

    [TestCase(LoginOutcomeFilter.Succeeded, AuditOutcome.Success)]
    [TestCase(LoginOutcomeFilter.Failed, AuditOutcome.Failure)]
    [TestCase(null, null)]
    public async Task FindAsync_MapsOutcomeFilterToAuditOutcome(LoginOutcomeFilter? filter, AuditOutcome? expected)
    {
        var reader = new RecordingAccountLoginEventReader();
        var source = Source(reader);

        await source.FindAsync(SubjectA, Now.AddDays(-1), Now, filter, 0, 20);

        Assert.That(reader.LastOutcome, Is.EqualTo(expected));
    }

    [Test]
    public async Task FindAsync_PassesAccountRangeSkipAndTakeToTheReader()
    {
        var reader = new RecordingAccountLoginEventReader();
        var source = Source(reader);

        await source.FindAsync(SubjectA, Now.AddDays(-30), Now, null, 40, 20);

        Assert.Multiple(() =>
        {
            Assert.That(reader.CallCount, Is.EqualTo(1));
            Assert.That(reader.LastAccountId, Is.EqualTo(Guid.Parse(SubjectA)));
            Assert.That(reader.LastFromUtc, Is.EqualTo(Now.AddDays(-30)));
            Assert.That(reader.LastToUtc, Is.EqualTo(Now));
            Assert.That(reader.LastSkip, Is.EqualTo(40));
            Assert.That(reader.LastTake, Is.EqualTo(20));
        });
    }

    [Test]
    public async Task FindAsync_MapsEventsInReaderOrder()
    {
        var reader = new RecordingAccountLoginEventReader(
            new AccountLoginEvent(Now, AuditOutcome.Success, SourceAddress),
            new AccountLoginEvent(Now.AddMinutes(-1), AuditOutcome.Failure, null));
        var source = Source(reader);

        var events = (await source.FindAsync(SubjectA, Now.AddDays(-1), Now, null, 0, 20)).Value!;

        Assert.Multiple(() =>
        {
            Assert.That(events, Has.Count.EqualTo(2));
            Assert.That(events[0].SubjectId, Is.EqualTo(SubjectA));
            Assert.That(events[0].OccurredAt, Is.EqualTo(Now));
            Assert.That(events[0].Succeeded, Is.True);
            Assert.That(events[0].SourceAddress, Is.EqualTo(SourceAddress));
            Assert.That(events[1].Succeeded, Is.False);
            Assert.That(events[1].SourceAddress, Is.Null);
        });
    }

    [Test]
    public async Task FindAsync_WhenAuditOutcomeIsDenied_MapsToNotSucceeded()
    {
        var reader = new RecordingAccountLoginEventReader(new AccountLoginEvent(Now, AuditOutcome.Denied, null));
        var source = Source(reader);

        var events = (await source.FindAsync(SubjectA, Now.AddDays(-1), Now, null, 0, 20)).Value!;

        Assert.That(events.Single().Succeeded, Is.False);
    }

    [Test]
    public async Task FindAsync_WhenReaderReturnsInvalid_ReturnsInvalidRequest()
    {
        var reader = new RecordingAccountLoginEventReader(new AccountLoginEvent(Now, AuditOutcome.Success, null))
        {
            FixedResult = AccountLoginEventReadResult.Invalid,
        };
        var source = Source(reader);

        var result = await source.FindAsync(SubjectA, Now.AddDays(-1), Now, null, 0, 20);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccess, Is.False);
            Assert.That(result.Error, Is.EqualTo(LoginHistoryCodes.InvalidRequest));
            Assert.That(reader.CallCount, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task FindAsync_WhenOutcomeFilterIsUnknown_ReturnsInvalidRequestAndDoesNotReadAudit()
    {
        var reader = new RecordingAccountLoginEventReader(new AccountLoginEvent(Now, AuditOutcome.Success, null));
        var source = Source(reader);

        var result = await source.FindAsync(SubjectA, Now.AddDays(-1), Now, (LoginOutcomeFilter)99, 0, 20);

        Assert.Multiple(() =>
        {
            Assert.That(result.Error, Is.EqualTo(LoginHistoryCodes.InvalidRequest));
            Assert.That(reader.CallCount, Is.Zero);
        });
    }

    [TestCase("user-a")]
    [TestCase("not-a-guid")]
    [TestCase("00000000-0000-0000-0000-000000000000")]
    [TestCase("' OR 1=1 --")]
    public async Task FindAsync_WhenSubjectIsNotAGuid_ReturnsEmptyAndDoesNotReadAudit(string subjectId)
    {
        var reader = new RecordingAccountLoginEventReader(new AccountLoginEvent(Now, AuditOutcome.Success, null));
        var source = Source(reader);

        var events = (await source.FindAsync(subjectId, Now.AddDays(-1), Now, null, 0, 20)).Value!;

        Assert.That(events, Is.Empty);
        Assert.That(reader.CallCount, Is.Zero);
    }

    [Test]
    public async Task FindAsync_WhenCancellationIsRequested_ReturnsCancelledAndDoesNotReadAudit()
    {
        var reader = new RecordingAccountLoginEventReader(new AccountLoginEvent(Now, AuditOutcome.Success, null));
        var source = Source(reader);

        var result = await source.FindAsync(
            SubjectA, Now.AddDays(-1), Now, null, 0, 20, new CancellationToken(canceled: true));

        Assert.Multiple(() =>
        {
            Assert.That(result.Error, Is.EqualTo(LoginHistoryCodes.Cancelled));
            Assert.That(reader.CallCount, Is.Zero);
        });
    }

    // #326: a database error of the reader is a typed Unavailable result, never an empty history or a 500.

    [Test]
    public async Task FindAsync_WhenTheDatabaseFails_ReturnsUnavailable()
    {
        var source = Source(FailingReader(new NpgsqlException("synthetic connection failure")));

        var result = await source.FindAsync(SubjectA, Now.AddDays(-1), Now, null, 0, 20);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccess, Is.False);
            Assert.That(result.Error, Is.EqualTo(LoginHistoryCodes.Unavailable));
        });
    }

    [Test]
    public async Task FindAsync_WhenTheDatabaseTimesOut_ReturnsUnavailable()
    {
        var source = Source(FailingReader(new TimeoutException("synthetic timeout")));

        var result = await source.FindAsync(SubjectA, Now.AddDays(-1), Now, null, 0, 20);

        Assert.That(result.Error, Is.EqualTo(LoginHistoryCodes.Unavailable));
    }

    // EF Core's execution strategy wraps a closed connection or a command timeout in InvalidOperationException.
    [Test]
    public async Task FindAsync_WhenTheDatabaseErrorIsWrappedByTheExecutionStrategy_ReturnsUnavailable()
    {
        var wrapped = new InvalidOperationException(
            "An exception has been raised that is likely due to a transient failure.",
            new NpgsqlException("synthetic connection failure"));
        var source = Source(FailingReader(wrapped));

        var result = await source.FindAsync(SubjectA, Now.AddDays(-1), Now, null, 0, 20);

        Assert.That(result.Error, Is.EqualTo(LoginHistoryCodes.Unavailable));
    }

    [Test]
    public async Task FindAsync_WhenATimeoutIsWrappedByTheExecutionStrategy_ReturnsUnavailable()
    {
        var wrapped = new InvalidOperationException("synthetic wrapper", new TimeoutException("synthetic timeout"));
        var source = Source(FailingReader(wrapped));

        var result = await source.FindAsync(SubjectA, Now.AddDays(-1), Now, null, 0, 20);

        Assert.That(result.Error, Is.EqualTo(LoginHistoryCodes.Unavailable));
    }

    [Test]
    public async Task FindAsync_WhenTheCallerCancelsDuringTheRead_PropagatesTheCancellationOfThatToken()
    {
        using var cancellation = new CancellationTokenSource();
        var readStarted = new TaskCompletionSource();
        CancellationToken received = default;
        var reader = new Mock<IAccountLoginEventReader>(MockBehavior.Strict);
        reader
            .Setup(r => r.ReadAsync(
                It.IsAny<Guid>(), It.IsAny<DateTimeOffset>(), It.IsAny<DateTimeOffset>(), It.IsAny<AuditOutcome?>(),
                It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns(async (Guid _, DateTimeOffset _, DateTimeOffset _, AuditOutcome? _, int _, int _,
                CancellationToken token) =>
            {
                received = token;
                readStarted.SetResult();
                await Task.Delay(Timeout.Infinite, token);
                return AccountLoginEventReadResult.Ok([]);
            });
        var source = Source(reader.Object);

        var find = source.FindAsync(SubjectA, Now.AddDays(-1), Now, null, 0, 20, cancellation.Token).AsTask();
        await readStarted.Task;
        await cancellation.CancelAsync();

        Assert.CatchAsync<OperationCanceledException>(async () => await find);
        Assert.That(received, Is.EqualTo(cancellation.Token));
    }

    [Test]
    public async Task FindAsync_WhenTheDatabaseReportsTheCancellationAsAnError_PropagatesIt()
    {
        using var cancellation = new CancellationTokenSource();
        var reader = new Mock<IAccountLoginEventReader>(MockBehavior.Strict);
        reader
            .Setup(r => r.ReadAsync(
                It.IsAny<Guid>(), It.IsAny<DateTimeOffset>(), It.IsAny<DateTimeOffset>(), It.IsAny<AuditOutcome?>(),
                It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns(async () =>
            {
                await cancellation.CancelAsync();
                throw new NpgsqlException("synthetic error after cancellation");
            });
        var source = Source(reader.Object);

        Assert.ThrowsAsync<NpgsqlException>(
            async () => await source.FindAsync(SubjectA, Now.AddDays(-1), Now, null, 0, 20, cancellation.Token));
    }

    [Test]
    public async Task FindAsync_WhenTheDatabaseFails_LogsOnlyTheErrorType()
    {
        const string SyntheticSql = "SELECT details FROM audit.audit_events WHERE resource_id = 'a1a1'";
        const string SyntheticConnection = "Host=audit-db;Username=audit_runtime;Password=synthetic-secret";
        var wrapped = new InvalidOperationException(
            "transient failure: " + SyntheticConnection,
            new NpgsqlException(SyntheticSql + "; " + SyntheticConnection));
        var logger = new EntryRecordingLogger<AuditLoginHistorySource>();
        var source = new AuditLoginHistorySource(FailingReader(wrapped), logger);

        await source.FindAsync(SubjectA, Now.AddDays(-1), Now, null, 0, 20);

        var (level, message, error) = logger.Entries.Single();
        Assert.Multiple(() =>
        {
            Assert.That(level, Is.EqualTo(LogLevel.Error));
            Assert.That(message, Does.Contain(nameof(NpgsqlException)));
            Assert.That(message, Does.Not.Contain("SELECT").And.Not.Contain("audit-db"));
            Assert.That(message, Does.Not.Contain("synthetic-secret").And.Not.Contain("transient failure"));
            Assert.That(error, Is.Null, "the error object is never passed to the logger");
        });
    }

    [Test]
    public void FindAsync_WhenTheReaderHasAnotherError_DoesNotTurnItIntoUnavailable()
    {
        var source = Source(FailingReader(new InvalidOperationException("synthetic programming error")));

        Assert.ThrowsAsync<InvalidOperationException>(
            async () => await source.FindAsync(SubjectA, Now.AddDays(-1), Now, null, 0, 20));
    }

    private static AuditLoginHistorySource Source(IAccountLoginEventReader reader) =>
        new(reader, NullLogger<AuditLoginHistorySource>.Instance);

    // A dependency failure is simulated with the error the dependency raises (RESULT-PATTERN.md allows it in tests).
    private static IAccountLoginEventReader FailingReader(Exception error)
    {
        var reader = new Mock<IAccountLoginEventReader>(MockBehavior.Strict);
        reader
            .Setup(r => r.ReadAsync(
                It.IsAny<Guid>(), It.IsAny<DateTimeOffset>(), It.IsAny<DateTimeOffset>(), It.IsAny<AuditOutcome?>(),
                It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(error);
        return reader.Object;
    }
}
