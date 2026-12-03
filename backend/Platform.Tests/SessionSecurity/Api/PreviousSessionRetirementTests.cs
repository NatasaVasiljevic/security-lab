using Microsoft.Extensions.Logging.Abstractions;
using Platform.Api.Modules.SessionSecurity.Rotation;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.SessionSecurity.Contracts;
using Platform.SessionSecurity.Domain;
using Platform.Tests.SessionSecurity.TestDoubles;

// IDN-11 TIM 09
namespace Platform.Tests.SessionSecurity.Api;

[TestFixture]
public sealed class PreviousSessionRetirementTests
{
    private const string PreviousToken = "previous-session-token";
    private const string NewToken = "new-login-session-token";
    private const string CorrelationId = "corr-1";
    private static readonly Guid LoggedInUser = new("11111111-2222-3333-4444-555555555555");
    private static readonly Guid OtherUser = new("66666666-7777-8888-9999-000000000000");
    private static readonly Guid SessionId = new("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid SessionHandle = new("aaaaaaaa-0000-0000-0000-000000000002");
    private static readonly DateTimeOffset Now = new(2026, 11, 10, 9, 0, 0, TimeSpan.Zero);

    private static Session PreviousSession(Guid owner) =>
        new(SessionId, owner, [1, 2, 3], SessionHandle, AuthLevel.Active, Now.AddHours(-1), Now.AddHours(7));

    private static PreviousSessionRetirement Retirement(FixedSessionStore store, ISessionSecurityAuditWriter auditWriter) =>
        new(store, auditWriter, new FixedTimeProvider(Now), NullLogger<PreviousSessionRetirement>.Instance);

    [Test]
    public async Task RetireAsync_WithNoCookie_ReturnsNothingToRetireWithoutWritingAudit()
    {
        // Arrange
        var store = new FixedSessionStore(knownToken: null, session: null);
        var auditWriter = new RecordingAuditWriter();

        // Act
        var result = await Retirement(store, auditWriter).RetireAsync(null, NewToken, LoggedInUser, CorrelationId);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(result.Succeeded, Is.True);
            Assert.That(result.Code, Is.EqualTo(SessionRetirementCodes.NothingToRetire));
            Assert.That(store.RevokedTokens, Is.Empty);
            Assert.That(auditWriter.Entries, Is.Empty);
        });
    }

    [Test]
    public async Task RetireAsync_WithUnknownToken_ReturnsNothingToRetireAndKeepsTheNewSession()
    {
        // Arrange
        var store = new FixedSessionStore(knownToken: "some-other-token", session: null);
        var auditWriter = new RecordingAuditWriter();

        // Act
        var result = await Retirement(store, auditWriter).RetireAsync(PreviousToken, NewToken, LoggedInUser, CorrelationId);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(result.Code, Is.EqualTo(SessionRetirementCodes.NothingToRetire));
            Assert.That(store.RevokedTokens, Is.EqualTo(new[] { PreviousToken }));
            Assert.That(auditWriter.Entries, Is.Empty);
        });
    }

    [Test]
    public async Task RetireAsync_WithValidPreviousSession_RevokesItAndAuditsALoginRotation()
    {
        // Arrange
        var store = new FixedSessionStore(PreviousToken, PreviousSession(LoggedInUser));
        var auditWriter = new RecordingAuditWriter();

        // Act
        var result = await Retirement(store, auditWriter).RetireAsync(PreviousToken, NewToken, LoggedInUser, CorrelationId);

        // Assert
        var entry = auditWriter.Entries.Single();
        Assert.Multiple(() =>
        {
            Assert.That(result.Code, Is.EqualTo(SessionRetirementCodes.Retired));
            Assert.That(store.RevokedTokens, Is.EqualTo(new[] { PreviousToken }));
            Assert.That(entry.EventType, Is.EqualTo(SessionSecurityAuditEvents.SessionRotated));
            Assert.That(entry.Trigger, Is.EqualTo(RotationTrigger.Login));
            Assert.That(entry.Outcome, Is.EqualTo(SessionRotationCodes.Rotated));
            Assert.That(entry.CorrelationId, Is.EqualTo(CorrelationId));
        });
    }

    [Test]
    public async Task RetireAsync_WithPlantedCookieOfAnotherAccount_AuditsTheAccountThatLoggedIn()
    {
        // Arrange
        var store = new FixedSessionStore(PreviousToken, PreviousSession(OtherUser));
        var auditWriter = new RecordingAuditWriter();

        // Act
        var result = await Retirement(store, auditWriter).RetireAsync(PreviousToken, NewToken, LoggedInUser, CorrelationId);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(result.Code, Is.EqualTo(SessionRetirementCodes.Retired));
            Assert.That(auditWriter.Entries.Single().SubjectId, Is.EqualTo(LoggedInUser.ToString("D")));
        });
    }

    [Test]
    public async Task RetireAsync_WithValidPreviousSession_WritesNoTokenOrHandleToTheAudit()
    {
        // Arrange
        var store = new FixedSessionStore(PreviousToken, PreviousSession(LoggedInUser));
        var auditWriter = new RecordingAuditWriter();

        // Act
        await Retirement(store, auditWriter).RetireAsync(PreviousToken, NewToken, LoggedInUser, CorrelationId);

        // Assert
        var written = auditWriter.Entries.Single().ToString();
        Assert.Multiple(() =>
        {
            Assert.That(written, Does.Not.Contain(PreviousToken));
            Assert.That(written, Does.Not.Contain(NewToken));
            Assert.That(written, Does.Not.Contain(SessionHandle.ToString()));
        });
    }

    [Test]
    public async Task RetireAsync_WhenAuditFails_ReturnsAuditFailedAndRevokesTheNewSession()
    {
        // Arrange
        var store = new FixedSessionStore(PreviousToken, PreviousSession(LoggedInUser));
        var auditWriter = new FailingAuditWriter();

        // Act
        var result = await Retirement(store, auditWriter).RetireAsync(PreviousToken, NewToken, LoggedInUser, CorrelationId);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.Code, Is.EqualTo(SessionRetirementCodes.AuditFailed));
            Assert.That(store.RevokedTokens, Is.EqualTo(new[] { PreviousToken, NewToken }));
        });
    }

    [Test]
    public async Task RetireAsync_WhenCancellationIsRequested_ReturnsCancelledAndRevokesTheNewSession()
    {
        // Arrange
        var store = new FixedSessionStore(PreviousToken, PreviousSession(LoggedInUser));
        var auditWriter = new RecordingAuditWriter();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        // Act
        var result = await Retirement(store, auditWriter)
            .RetireAsync(PreviousToken, NewToken, LoggedInUser, CorrelationId, cancellation.Token);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(result.Code, Is.EqualTo(SessionRetirementCodes.Cancelled));
            Assert.That(store.RevokedTokens, Is.EqualTo(new[] { NewToken }));
            Assert.That(auditWriter.Entries, Is.Empty);
        });
    }

    [Test]
    public async Task RetireAsync_WithEmptyUser_ReturnsInvalidRequestAndRevokesTheNewSession()
    {
        // Arrange
        var store = new FixedSessionStore(PreviousToken, PreviousSession(LoggedInUser));
        var auditWriter = new RecordingAuditWriter();

        // Act
        var result = await Retirement(store, auditWriter).RetireAsync(PreviousToken, NewToken, Guid.Empty, CorrelationId);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(result.Code, Is.EqualTo(SessionRetirementCodes.InvalidRequest));
            Assert.That(store.RevokedTokens, Is.EqualTo(new[] { NewToken }));
            Assert.That(auditWriter.Entries, Is.Empty);
        });
    }

    [Test]
    public async Task RetireAsync_WithEmptyNewToken_ReturnsInvalidRequestWithoutTouchingTheStore()
    {
        // Arrange
        var store = new FixedSessionStore(PreviousToken, PreviousSession(LoggedInUser));
        var auditWriter = new RecordingAuditWriter();

        // Act
        var result = await Retirement(store, auditWriter).RetireAsync(PreviousToken, " ", LoggedInUser, CorrelationId);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(result.Code, Is.EqualTo(SessionRetirementCodes.InvalidRequest));
            Assert.That(store.RevokedTokens, Is.Empty);
        });
    }

    [Test]
    public void Failed_WithASuccessCode_ReturnsInvalidRequest()
    {
        // Act
        var result = SessionRetirementResult.Failed(SessionRetirementCodes.Retired);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.Code, Is.EqualTo(SessionRetirementCodes.InvalidRequest));
        });
    }
}
