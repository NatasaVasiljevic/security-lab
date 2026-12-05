using Moq;
using OtpNet;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Enums.Mfa;
using Platform.Identity.Helpers.Mfa;
using Platform.Identity.Models.Credentials;

namespace Platform.Identity.Tests.Services.Mfa;

/// <summary>
/// IDN-07 with IDN-06: a session that is no longer usable (no token, not found, revoked, or refused by the lock in
/// the transaction) is <see cref="MfaOutcome.SessionInvalid"/> on every MFA operation, so the controller answers
/// like the session check middleware. A valid session refused for another reason (wrong step-up password, an
/// account that may not use the required enrollment, the wrong session level) stays
/// <see cref="MfaOutcome.Unauthorized"/> and is not signed out.
/// </summary>
[TestFixture]
[Category("IDN-07")]
[Category("US-17")]
public sealed class MfaServiceSessionInvalidTests : MfaServiceTestBase
{
    private const string Code = "123456";

    // EnrollAsync

    [Test]
    public async Task Enroll_WithUnknownSession_IsSessionInvalid_AndChecksNoPassword()
    {
        // Arrange
        SetupUnknownSession();

        // Act
        var (outcome, uri) = await _service.EnrollAsync(Token, Password, "corr-unknown", CancellationToken.None);

        // Assert
        Assert.That(outcome, Is.EqualTo(MfaOutcome.SessionInvalid));
        Assert.That(uri, Is.Null);
        VerifyPasswordChecked(Times.Never());
        Assert.That(_auditWrites, Is.Empty);
    }

    [Test]
    public async Task Enroll_WithRevokedSession_IsSessionInvalid_AndChecksNoPassword()
    {
        // Arrange
        SetupRevokedSession();

        // Act
        var (outcome, _) = await _service.EnrollAsync(Token, Password, "corr-revoked", CancellationToken.None);

        // Assert
        Assert.That(outcome, Is.EqualTo(MfaOutcome.SessionInvalid));
        VerifyPasswordChecked(Times.Never());
        Assert.That(_auditWrites, Is.Empty);
    }

    [Test]
    [Category("US-19")]
    public async Task EnrollRequired_WithoutToken_IsSessionInvalid()
    {
        // Act
        var (outcome, uri) = await _service.EnrollRequiredAsync(null, "corr-no-token", CancellationToken.None);

        // Assert
        Assert.That(outcome, Is.EqualTo(MfaOutcome.SessionInvalid));
        Assert.That(uri, Is.Null);
        Assert.That(_auditWrites, Is.Empty);
    }

    [Test]
    [Category("US-19")]
    public async Task EnrollRequired_WithUnknownSession_IsSessionInvalid()
    {
        // Arrange
        SetupUnknownSession();

        // Act
        var (outcome, _) = await _service.EnrollRequiredAsync(Token, "corr-unknown", CancellationToken.None);

        // Assert
        Assert.That(outcome, Is.EqualTo(MfaOutcome.SessionInvalid));
        Assert.That(_auditWrites, Is.Empty);
    }

    [Test]
    [Category("US-19")]
    public async Task EnrollRequired_WithRevokedSession_IsSessionInvalid_AndReadsNoMfaState()
    {
        // Arrange
        SetupRevokedSession(AuthLevel.MfaPending);

        // Act
        var (outcome, _) = await _service.EnrollRequiredAsync(Token, "corr-revoked", CancellationToken.None);

        // Assert
        Assert.That(outcome, Is.EqualTo(MfaOutcome.SessionInvalid));
        // The answer must not depend on the MFA state or the role, so neither is read.
        _credentials.Verify(store => store.GetAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        _credentials.Verify(store => store.GetRoleAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Test]
    [Category("US-19")]
    public async Task EnrollRequired_WhenSessionIsNoLongerActiveAtTheWrite_IsSessionInvalid_AndStoresNothing()
    {
        // Arrange
        SetupRequiredEnrollment();
        SetupLockFails();

        // Act
        var (outcome, uri) = await _service.EnrollRequiredAsync(Token, "corr-lock", CancellationToken.None);

        // Assert
        Assert.That(outcome, Is.EqualTo(MfaOutcome.SessionInvalid));
        Assert.That(uri, Is.Null);
        VerifyLockedSession(AuthLevel.MfaPending);
        VerifyCreatePending(Times.Never());
        VerifyCommitted(false);
    }

    [Test]
    public async Task ConfirmEnroll_WithoutToken_IsSessionInvalid()
    {
        // Act
        var (outcome, session) = await _service.ConfirmEnrollAsync(null, Code, "corr-no-token", CancellationToken.None);

        // Assert
        Assert.That(outcome, Is.EqualTo(MfaOutcome.SessionInvalid));
        Assert.That(session, Is.Null);
        Assert.That(_auditWrites, Is.Empty);
    }

    [Test]
    public async Task ConfirmEnroll_WithRevokedSession_IsSessionInvalid_AndReadsNoMfaState()
    {
        // Arrange
        SetupRevokedSession();

        // Act
        var (outcome, _) = await _service.ConfirmEnrollAsync(Token, Code, "corr-revoked", CancellationToken.None);

        // Assert
        Assert.That(outcome, Is.EqualTo(MfaOutcome.SessionInvalid));
        _credentials.Verify(store => store.GetAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        Assert.That(_auditWrites, Is.Empty);
    }

    // ConfirmEnrollRequiredAsync

    [Test]
    [Category("US-19")]
    public async Task ConfirmRequired_WithoutToken_IsSessionInvalid()
    {
        // Act
        var outcome = await _service.ConfirmEnrollRequiredAsync(null, Code, "corr-no-token", CancellationToken.None);

        // Assert
        Assert.That(outcome, Is.EqualTo(MfaOutcome.SessionInvalid));
        Assert.That(_auditWrites, Is.Empty);
    }

    [Test]
    [Category("US-19")]
    public async Task ConfirmRequired_WithUnknownSession_IsSessionInvalid()
    {
        // Arrange
        SetupUnknownSession();

        // Act
        var outcome = await _service.ConfirmEnrollRequiredAsync(Token, Code, "corr-unknown", CancellationToken.None);

        // Assert
        Assert.That(outcome, Is.EqualTo(MfaOutcome.SessionInvalid));
        Assert.That(_auditWrites, Is.Empty);
    }

    [Test]
    [Category("US-19")]
    public async Task ConfirmRequired_WithRevokedSession_IsSessionInvalid_AndReadsNoMfaState()
    {
        // Arrange
        SetupRevokedSession(AuthLevel.MfaPending);

        // Act
        var outcome = await _service.ConfirmEnrollRequiredAsync(Token, Code, "corr-revoked", CancellationToken.None);

        // Assert
        Assert.That(outcome, Is.EqualTo(MfaOutcome.SessionInvalid));
        _credentials.Verify(store => store.GetAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        _credentials.Verify(store => store.GetRoleAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Test]
    [Category("US-19")]
    public async Task ConfirmRequired_WhenSessionIsNoLongerActiveAtTheWrite_IsSessionInvalid_AndAuditsSessionInactive()
    {
        // Arrange
        var current = DateTimeOffset.UtcNow;
        var secret = TotpHelpers.GenerateSecret();
        SetupConfirmation(secret, current);
        SetupSession(AuthLevel.MfaPending, current);
        _credentials.Setup(store => store.GetRoleAsync(UserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(AccountRole.Teacher);
        _mfaPolicy.Setup(policy => policy.IsRequiredFor(AccountRole.Teacher)).Returns(true);
        SetupLockFails();
        var code = new Totp(Base32Encoding.ToBytes(secret)).ComputeTotp(current.UtcDateTime);

        // Act
        var outcome = await _service.ConfirmEnrollRequiredAsync(Token, code, "corr-lock", CancellationToken.None);

        // Assert
        Assert.That(outcome, Is.EqualTo(MfaOutcome.SessionInvalid));
        VerifyLockedSession(AuthLevel.MfaPending);
        VerifyConfirm(Times.Never());
        VerifyCommitted(false);
        // The audit reason does not change: the answer is new, the record is the same.
        VerifyAuditDoesNotContainSecret("session_inactive");
    }

    // VerifyAsync

    [Test]
    [Category("US-18")]
    public async Task Verify_WithoutToken_IsSessionInvalid()
    {
        // Act
        var (outcome, session) = await _service.VerifyAsync(null, Code, "corr-no-token", CancellationToken.None);

        // Assert
        Assert.That(outcome, Is.EqualTo(MfaOutcome.SessionInvalid));
        Assert.That(session, Is.Null);
        Assert.That(_auditWrites, Is.Empty);
    }

    [Test]
    [Category("US-18")]
    public async Task Verify_WithUnknownSession_IsSessionInvalid()
    {
        // Arrange
        SetupUnknownSession();

        // Act
        var (outcome, _) = await _service.VerifyAsync(Token, Code, "corr-unknown", CancellationToken.None);

        // Assert
        Assert.That(outcome, Is.EqualTo(MfaOutcome.SessionInvalid));
        Assert.That(_auditWrites, Is.Empty);
    }

    [Test]
    [Category("US-18")]
    public async Task Verify_WithRevokedSession_IsSessionInvalid_AndChecksNoCode()
    {
        // Arrange
        SetupRevokedSession(AuthLevel.MfaPending);

        // Act
        var (outcome, _) = await _service.VerifyAsync(Token, Code, "corr-revoked", CancellationToken.None);

        // Assert
        Assert.That(outcome, Is.EqualTo(MfaOutcome.SessionInvalid));
        _credentials.Verify(store => store.GetAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        Assert.That(_auditWrites, Is.Empty);
    }

    [Test]
    [Category("US-18")]
    public async Task Verify_WithActiveSession_IsUnauthorized_AndNotSessionInvalid()
    {
        // Arrange
        // An Active session is valid; it only has no second factor to give.
        SetupSession(AuthLevel.Active);

        // Act
        var (outcome, _) = await _service.VerifyAsync(Token, Code, "corr-active", CancellationToken.None);

        // Assert
        Assert.That(outcome, Is.EqualTo(MfaOutcome.Unauthorized));
        _credentials.Verify(store => store.GetAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Test]
    [Category("US-18")]
    public async Task Verify_WhenMfaIsNotEnabled_IsUnauthorized_AndNotSessionInvalid()
    {
        // Arrange
        SetupSession(AuthLevel.MfaPending);
        _credentials.Setup(store => store.GetAsync(UserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((MfaCredentials?)null);

        // Act
        var (outcome, _) = await _service.VerifyAsync(Token, Code, "corr-no-mfa", CancellationToken.None);

        // Assert
        Assert.That(outcome, Is.EqualTo(MfaOutcome.Unauthorized));
    }

    private void SetupRequiredEnrollment()
    {
        SetupSession(AuthLevel.MfaPending);
        _credentials.Setup(store => store.GetAsync(UserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((MfaCredentials?)null);
        _credentials.Setup(store => store.GetRoleAsync(UserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(AccountRole.Teacher);
        _mfaPolicy.Setup(policy => policy.IsRequiredFor(AccountRole.Teacher)).Returns(true);
    }

    private void SetupLockFails() =>
        _work.Setup(work => work.TryLockActiveSessionAsync(
                It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<AuthLevel>(), It.IsAny<DateTimeOffset>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
}
