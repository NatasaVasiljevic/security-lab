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

    [Test]
    public void FindAsync_WhenTheReadIsCancelled_PropagatesTheCancellation()
    {
        var source = Source(FailingReader(new OperationCanceledException()));

        Assert.ThrowsAsync<OperationCanceledException>(
            async () => await source.FindAsync(SubjectA, Now.AddDays(-1), Now, null, 0, 20));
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
