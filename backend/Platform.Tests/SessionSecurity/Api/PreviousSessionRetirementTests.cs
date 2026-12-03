using Microsoft.Extensions.Logging.Abstractions;
using Platform.Api.Modules.SessionSecurity.Rotation;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.SessionSecurity.Domain;
using Platform.Tests.SessionSecurity.TestDoubles;

// IDN-11 TIM 09
namespace Platform.Tests.SessionSecurity.Api;

[TestFixture]
public sealed class PreviousSessionRetirementTests
{
    private const string PreviousToken = "previous-session-token";
    private const string CorrelationId = "corr-1";
    private static readonly Guid UserId = new("11111111-2222-3333-4444-555555555555");
    private static readonly DateTimeOffset Now = new(2026, 11, 10, 9, 0, 0, TimeSpan.Zero);

    private static Session RevokedSession() =>
        new(Guid.NewGuid(), UserId, [1, 2, 3], Guid.NewGuid(), AuthLevel.Active, Now.AddHours(-1), Now.AddHours(7));

    [Test]
    public async Task RetireAsync_WithNoCookie_ReturnsTrueWithoutWritingAudit()
    {
        var store = new FixedSessionStore(knownToken: null, session: null);
        var auditWriter = new RecordingAuditWriter();
        var retirement = new PreviousSessionRetirement(
            store, auditWriter, new FixedTimeProvider(Now), NullLogger<PreviousSessionRetirement>.Instance);

        var result = await retirement.RetireAsync(null, CorrelationId);

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.True);
            Assert.That(auditWriter.Entries, Is.Empty);
        });
    }

    [Test]
    public async Task RetireAsync_WithUnknownToken_ReturnsTrueWithoutWritingAudit()
    {
        var store = new FixedSessionStore(knownToken: "some-other-token", session: null);
        var auditWriter = new RecordingAuditWriter();
        var retirement = new PreviousSessionRetirement(
            store, auditWriter, new FixedTimeProvider(Now), NullLogger<PreviousSessionRetirement>.Instance);

        var result = await retirement.RetireAsync(PreviousToken, CorrelationId);

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.True);
            Assert.That(auditWriter.Entries, Is.Empty);
        });
    }

    [Test]
    public async Task RetireAsync_WithValidPreviousSession_WritesOneAuditEntryWithoutAToken()
    {
        var session = RevokedSession();
        var store = new FixedSessionStore(PreviousToken, session);
        var auditWriter = new RecordingAuditWriter();
        var retirement = new PreviousSessionRetirement(
            store, auditWriter, new FixedTimeProvider(Now), NullLogger<PreviousSessionRetirement>.Instance);

        var result = await retirement.RetireAsync(PreviousToken, CorrelationId);

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.True);
            Assert.That(auditWriter.Entries, Has.Count.EqualTo(1));
            Assert.That(auditWriter.Entries[0].SubjectId, Is.EqualTo(UserId.ToString("D")));
            Assert.That(auditWriter.Entries[0].Trigger, Is.EqualTo(RotationTrigger.Login));
            Assert.That(auditWriter.Entries[0].Outcome, Is.EqualTo(SessionRotationCodes.Rotated));
            Assert.That(auditWriter.Entries[0].ToString(), Does.Not.Contain(PreviousToken));
        });
    }

    [Test]
    public async Task RetireAsync_WhenAuditFails_ReturnsFalse()
    {
        var store = new FixedSessionStore(PreviousToken, RevokedSession());
        var auditWriter = new FailingAuditWriter();
        var retirement = new PreviousSessionRetirement(
            store, auditWriter, new FixedTimeProvider(Now), NullLogger<PreviousSessionRetirement>.Instance);

        var result = await retirement.RetireAsync(PreviousToken, CorrelationId);

        Assert.That(result, Is.False);
    }

    [Test]
    public async Task RetireAsync_WhenStoreThrowsADatabaseError_ReturnsFalse()
    {
        var store = new ThrowingSessionStore(new FakeDbException());
        var auditWriter = new RecordingAuditWriter();
        var retirement = new PreviousSessionRetirement(
            store, auditWriter, new FixedTimeProvider(Now), NullLogger<PreviousSessionRetirement>.Instance);

        var result = await retirement.RetireAsync(PreviousToken, CorrelationId);

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.False);
            Assert.That(auditWriter.Entries, Is.Empty);
        });
    }

    private sealed class FakeDbException : System.Data.Common.DbException
    {
        public FakeDbException() : base("simulated database failure")
        {
        }
    }
}
