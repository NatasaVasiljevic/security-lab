using System.Data.Common;
using Moq;
using Platform.Identity.Enums.Mfa;
using Platform.Audit.Contracts;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Models.Credentials;

namespace Platform.Identity.Tests.Services.Mfa;

/// <summary>IDN-06 enrollment (EnrollAsync): who may start it and what is stored.</summary>
[TestFixture]
[Category("US-17")]
public sealed class MfaServiceEnrollTests : MfaServiceTestBase
{
    [Test]
    public async Task Enroll_WithoutToken_IsSessionInvalid_AndWritesNoAudit()
    {
        // Arrange
        const string? noToken = null;

        // Act
        var result = await _service.EnrollAsync(noToken, Password, "corr-1", CancellationToken.None);

        // Assert
        Assert.That(result.Outcome, Is.EqualTo(MfaOutcome.SessionInvalid));
        Assert.That(result.Uri, Is.Null);
        Assert.That(_auditWrites, Is.Empty);
    }

    [Test]
    [Category("US-14")]
    public async Task Enroll_WithActiveSessionPastItsActivityTimeout_IsSessionInvalid_AndWritesNoAudit()
    {
        // Arrange
        // Within its absolute lifetime, but its last request was longer ago than the activity timeout.
        SetupSession(idleFor: TimeSpan.FromMinutes(_sessionOptions.Value.ActivityTimeoutMinutes));

        // Act
        var result = await _service.EnrollAsync(Token, Password, "corr-idle", CancellationToken.None);

        // Assert
        Assert.That(result.Outcome, Is.EqualTo(MfaOutcome.SessionInvalid));
        Assert.That(result.Uri, Is.Null);
        Assert.That(_auditWrites, Is.Empty);
    }

    [Test]
    public async Task Enroll_WithMfaPendingSession_IsUnauthorized()
    {
        // Arrange
        SetupSession(AuthLevel.MfaPending);

        // Act
        var result = await _service.EnrollAsync(Token, Password, "corr-2", CancellationToken.None);

        // Assert
        Assert.That(result.Outcome, Is.EqualTo(MfaOutcome.Unauthorized));
        _credentials.Verify(store => store.GetAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Test]
    [Category("US-19")]
    public async Task EnrollRequired_WhenRoleDoesNotRequireMfa_IsUnauthorized()
    {
        // Arrange
        SetupSession(AuthLevel.MfaPending);
        _credentials.Setup(store => store.GetAsync(UserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((MfaCredentials?)null);
        _credentials.Setup(store => store.GetRoleAsync(UserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(AccountRole.Student);
        _mfaPolicy.Setup(policy => policy.IsRequiredFor(AccountRole.Student)).Returns(false);

        // Act
        var result = await _service.EnrollRequiredAsync(Token, "corr-2", CancellationToken.None);

        // Assert
        Assert.That(result.Outcome, Is.EqualTo(MfaOutcome.Unauthorized));
        VerifyCreatePending(Times.Never());
    }

    [Test]
    [Category("US-19")]
    public async Task EnrollRequired_WhenMfaIsAlreadyEnabled_IsUnauthorized()
    {
        // A stolen password must not replace an authenticator that exists, even for a role that requires MFA.
        // Arrange
        SetupSession(AuthLevel.MfaPending);
        _credentials.Setup(store => store.GetAsync(UserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MfaCredentials(UserId)
            {
                MfaEnabled = true,
                TotpSecretCiphertext = "existing-ciphertext",
                TotpSecretKeyVersion = 1
            });
        _mfaPolicy.Setup(policy => policy.IsRequiredFor(It.IsAny<AccountRole>())).Returns(true);

        // Act
        var result = await _service.EnrollRequiredAsync(Token, "corr-replace", CancellationToken.None);

        // Assert
        Assert.That(result.Outcome, Is.EqualTo(MfaOutcome.Unauthorized));
        VerifyCreatePending(Times.Never());
    }

    [Test]
    [Category("US-19")]
    public async Task EnrollRequired_WhenRoleRequiresMfa_CreatesPendingEnrollment()
    {
        // Arrange
        SetupSession(AuthLevel.MfaPending);
        _credentials.Setup(store => store.GetAsync(UserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((MfaCredentials?)null);
        _credentials.Setup(store => store.GetRoleAsync(UserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(AccountRole.Teacher);
        _credentials.Setup(store => store.GetEmailAsync(UserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync("teacher@example.test");
        _mfaPolicy.Setup(policy => policy.IsRequiredFor(AccountRole.Teacher)).Returns(true);

        // Act
        var result = await _service.EnrollRequiredAsync(Token, "corr-required", CancellationToken.None);

        // Assert
        Assert.That(result.Outcome, Is.EqualTo(MfaOutcome.Success));
        Assert.That(result.Uri, Does.StartWith("otpauth://totp/"));
        VerifyLockedSession(AuthLevel.MfaPending);
        VerifyCreatePending(Times.Once());
    }

    [Test]
    [Category("US-19")]
    public async Task EnrollRequired_WithActiveSession_IsUnauthorized()
    {
        // Arrange
        SetupSession(AuthLevel.Active);
        _credentials.Setup(store => store.GetAsync(UserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((MfaCredentials?)null);

        // Act
        var result = await _service.EnrollRequiredAsync(Token, "corr-required-active", CancellationToken.None);

        // Assert
        Assert.That(result.Outcome, Is.EqualTo(MfaOutcome.Unauthorized));
        VerifyCreatePending(Times.Never());
    }

    [Test]
    public async Task Enroll_WhenMfaIsAlreadyEnabled_IsConflict_AndDoesNotReplaceSecret()
    {
        // Arrange
        SetupSession();
        var credentials = new MfaCredentials(UserId)
        {
            MfaEnabled = true,
            TotpSecretCiphertext = "existing-ciphertext",
            TotpSecretKeyVersion = 1
        };
        _credentials.Setup(store => store.GetAsync(UserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(credentials);

        // Act
        var result = await _service.EnrollAsync(Token, Password, "corr-3", CancellationToken.None);

        // Assert
        Assert.That(result.Outcome, Is.EqualTo(MfaOutcome.AlreadyEnabled));
        Assert.That(result.Uri, Is.Null);
        VerifyCreatePending(Times.Never());
        Assert.That(_auditWrites, Is.Empty);
    }

    [Test]
    public async Task Enroll_WithActiveSession_IsSuccess_AndCreatesPendingEnrollment_AndReturnsTotpUri()
    {
        // Arrange
        SetupSession();
        _credentials.Setup(store => store.GetAsync(UserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((MfaCredentials?)null);
        _credentials.Setup(store => store.GetEmailAsync(UserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync("student@example.test");

        // Act
        var result = await _service.EnrollAsync(Token, Password, "corr-success", CancellationToken.None);

        // Assert
        Assert.That(result.Outcome, Is.EqualTo(MfaOutcome.Success));
        Assert.That(result.Uri, Does.StartWith("otpauth://totp/"));
        Assert.That(result.Uri, Does.Contain("student%40example.test"));
        VerifyLockedSession(AuthLevel.Active);
        _work.Verify(work => work.TryCreatePendingAsync(
            UserId, It.Is<string>(ciphertext => ciphertext.Length > 0), 1, _now.AddMinutes(10), _now,
            It.IsAny<CancellationToken>()), Times.Once);
        VerifyCommitted(true);
        var started = _auditWrites.Single();
        Assert.That(started.Draft.EventType, Is.EqualTo(AuditEventTypes.AuthMfaEnrollmentStarted));
        Assert.That(started.Transaction, Is.Null);
        Assert.That(started.Context.Actor, Is.EqualTo(AuditActor.ForUser(UserId)));
    }

    [Test]
    public async Task Enroll_WithUnexpiredPendingEnrollment_IsEnrollmentPending()
    {
        // Arrange
        SetupSession();
        _credentials.Setup(store => store.GetAsync(UserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MfaCredentials(UserId)
            {
                PendingTotpSecretCiphertext = "pending-ciphertext",
                PendingTotpSecretKeyVersion = 1,
                PendingEnrollmentExpiresAt = _now.AddMinutes(5)
            });
        _credentials.Setup(store => store.GetEmailAsync(UserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync("student@example.test");
        _work.Setup(work => work.TryCreatePendingAsync(
                It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<DateTimeOffset>(),
                It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        // Act
        var result = await _service.EnrollAsync(Token, Password, "corr-4", CancellationToken.None);

        // Assert
        Assert.That(result.Outcome, Is.EqualTo(MfaOutcome.EnrollmentPending));
        Assert.That(result.Uri, Is.Null);
        VerifyCreatePending(Times.Once());
        VerifyCommitted(false);
    }

    // IDN-03 and IDN-07: the session and the account are checked again under a lock in the writing transaction.
    [Test]
    public async Task Enroll_WhenSessionOrAccountIsNoLongerActiveAtTheWrite_IsSessionInvalid_AndStoresNothing()
    {
        // Arrange
        SetupSession();
        _credentials.Setup(store => store.GetAsync(UserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((MfaCredentials?)null);
        _credentials.Setup(store => store.GetEmailAsync(UserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync("student@example.test");
        _work.Setup(work => work.TryLockActiveSessionAsync(
                It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<AuthLevel>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        // Act
        var result = await _service.EnrollAsync(Token, Password, "corr-enroll-blocked", CancellationToken.None);

        // Assert
        Assert.That(result.Outcome, Is.EqualTo(MfaOutcome.SessionInvalid));
        Assert.That(result.Uri, Is.Null);
        VerifyLockedSession(AuthLevel.Active);
        VerifyCreatePending(Times.Never());
        VerifyCommitted(false);
        Assert.That(_auditWrites, Is.Empty);
    }

    [Test]
    public async Task Enroll_WhenTheDatabaseFails_IsUnavailable()
    {
        // Arrange
        SetupSession();
        _credentials.Setup(store => store.GetAsync(UserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((MfaCredentials?)null);
        _credentials.Setup(store => store.GetEmailAsync(UserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync("student@example.test");
        _work.Setup(work => work.TryCreatePendingAsync(
                It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<DateTimeOffset>(),
                It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new Microsoft.EntityFrameworkCore.DbUpdateException("storage failed"));

        // Act
        var result = await _service.EnrollAsync(Token, Password, "corr-db-down", CancellationToken.None);

        // Assert
        Assert.That(result.Outcome, Is.EqualTo(MfaOutcome.Unavailable));
        Assert.That(result.Uri, Is.Null);
        Assert.That(_auditWrites, Is.Empty);
    }

    // IDN-06 (#252) step-up: the current password of the session's account is checked before enrollment.

    [Test]
    public async Task Enroll_WithCorrectPassword_IsSuccess_AndChecksTheSessionAccountsEmail()
    {
        // Arrange
        SetupSession();
        _credentials.Setup(store => store.GetAsync(UserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((MfaCredentials?)null);

        // Act
        var result = await _service.EnrollAsync(Token, Password, "corr-step-up", CancellationToken.None);

        // Assert
        Assert.That(result.Outcome, Is.EqualTo(MfaOutcome.Success));
        _verifier.Verify(verifier => verifier.VerifyAsync(Email, Password, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Test]
    public async Task Enroll_WithWrongPassword_IsUnauthorized_AndStoresNothing_AndAuditsInvalidPassword()
    {
        // Arrange
        SetupSession();
        SetupPasswordCheck(CredentialResult.Invalid);

        // Act
        var result = await _service.EnrollAsync(Token, "wrong-password", "corr-wrong-password", CancellationToken.None);

        // Assert
        Assert.That(result.Outcome, Is.EqualTo(MfaOutcome.Unauthorized));
        Assert.That(result.Uri, Is.Null);
        // Nothing about MFA is read or written before the password is accepted.
        _credentials.Verify(store => store.GetAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        _credentials.Verify(store => store.BeginAsync(It.IsAny<CancellationToken>()), Times.Never);
        VerifyCreatePending(Times.Never());
        VerifyAuditDoesNotContainSecret("invalid_password", AuditEventTypes.AuthMfaEnrollmentStarted);
        Assert.That(_auditWrites.Single().Context.Actor, Is.EqualTo(AuditActor.ForUser(UserId)));
        Assert.That(string.Join('|', _auditWrites.Single().Draft.Details!.Values), Does.Not.Contain("wrong-password"));
    }

    [Test]
    public async Task Enroll_WhenTheAccountIsLocked_IsUnauthorized_AndAuditsAccountLocked()
    {
        // Arrange
        SetupSession();
        SetupPasswordCheck(CredentialResult.LockedOut(UserId));

        // Act
        var result = await _service.EnrollAsync(Token, Password, "corr-locked", CancellationToken.None);

        // Assert
        Assert.That(result.Outcome, Is.EqualTo(MfaOutcome.Unauthorized));
        VerifyCreatePending(Times.Never());
        VerifyAuditDoesNotContainSecret("account_locked", AuditEventTypes.AuthMfaEnrollmentStarted);
    }

    [Test]
    public async Task Enroll_WithWrongPasswordWhenMfaIsAlreadyEnabled_IsUnauthorized_AndNotConflict()
    {
        // Arrange
        SetupSession();
        _credentials.Setup(store => store.GetAsync(UserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MfaCredentials(UserId) { MfaEnabled = true });
        SetupPasswordCheck(CredentialResult.Invalid);

        // Act
        var result = await _service.EnrollAsync(Token, "wrong-password", "corr-wrong-enabled", CancellationToken.None);

        // Assert
        Assert.That(result.Outcome, Is.EqualTo(MfaOutcome.Unauthorized));
    }

    [Test]
    public async Task Enroll_WhenTheVerifierAcceptsAnotherAccount_IsUnauthorized()
    {
        // Arrange
        SetupSession();
        SetupPasswordCheck(new CredentialResult(true, AccountRole.Student, Guid.NewGuid(), AccountStatus.Active));

        // Act
        var result = await _service.EnrollAsync(Token, Password, "corr-other-account", CancellationToken.None);

        // Assert
        Assert.That(result.Outcome, Is.EqualTo(MfaOutcome.Unauthorized));
        VerifyCreatePending(Times.Never());
        VerifyAuditDoesNotContainSecret("invalid_password", AuditEventTypes.AuthMfaEnrollmentStarted);
    }

    [TestCase(null)]
    [TestCase("")]
    public async Task Enroll_WithoutPassword_IsInvalidRequest_AndChargesNoAttempt(string? password)
    {
        // Arrange
        SetupSession();

        // Act
        var result = await _service.EnrollAsync(Token, password, "corr-no-password", CancellationToken.None);

        // Assert
        Assert.That(result.Outcome, Is.EqualTo(MfaOutcome.InvalidRequest));
        VerifyPasswordChecked(Times.Never());
        Assert.That(_auditWrites, Is.Empty);
    }

    [Test]
    public async Task Enroll_WithTooLongPassword_IsInvalidRequest_AndChargesNoAttempt()
    {
        // Arrange
        SetupSession();
        var password = new string('x', Platform.Identity.Services.Credentials.CredentialVerifier.MaxPasswordLength + 1);

        // Act
        var result = await _service.EnrollAsync(Token, password, "corr-long-password", CancellationToken.None);

        // Assert
        Assert.That(result.Outcome, Is.EqualTo(MfaOutcome.InvalidRequest));
        VerifyPasswordChecked(Times.Never());
    }

    // CONTRACTS.md, producer obligation 3: the attempt is charged before the hash, so a client that disconnects
    // during the check must not lose the lockout update or the refusal record.
    [Test]
    public async Task Enroll_WhenRequestIsCancelledDuringThePasswordCheck_IsUnauthorized_AndStillAuditsTheRefusal()
    {
        // Arrange
        SetupSession();
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        // Like EF after a disconnect: with the request's cancelled token the verifier's lockout update throws.
        _verifier.Setup(verifier => verifier.VerifyAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.Is<CancellationToken>(token => token.IsCancellationRequested)))
            .ThrowsAsync(new OperationCanceledException());
        _verifier.Setup(verifier => verifier.VerifyAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.Is<CancellationToken>(token => !token.IsCancellationRequested)))
            .ReturnsAsync(CredentialResult.Invalid);

        // Act
        var result = await _service.EnrollAsync(Token, "wrong-password", "corr-cancelled", cancelled.Token);

        // Assert
        Assert.That(result.Outcome, Is.EqualTo(MfaOutcome.Unauthorized));
        _verifier.Verify(verifier => verifier.VerifyAsync(Email, "wrong-password", CancellationToken.None), Times.Once);
        VerifyAuditDoesNotContainSecret("invalid_password", AuditEventTypes.AuthMfaEnrollmentStarted);
    }

    [Test]
    public async Task Enroll_WhenThePasswordCheckDatabaseFails_IsUnavailable_AndStoresNothing()
    {
        // Arrange
        SetupSession();
        _verifier.Setup(verifier => verifier.VerifyAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new Microsoft.EntityFrameworkCore.DbUpdateException("storage failed"));

        // Act
        var result = await _service.EnrollAsync(Token, Password, "corr-verifier-down", CancellationToken.None);

        // Assert
        Assert.That(result.Outcome, Is.EqualTo(MfaOutcome.Unavailable));
        VerifyCreatePending(Times.Never());
        Assert.That(_auditWrites, Is.Empty);
    }

    [Test]
    public async Task Enroll_WithoutSession_IsSessionInvalid_AndChecksNoPassword()
    {
        // Arrange
        const string? noToken = null;

        // Act
        var result = await _service.EnrollAsync(noToken, Password, "corr-no-session", CancellationToken.None);

        // Assert
        Assert.That(result.Outcome, Is.EqualTo(MfaOutcome.SessionInvalid));
        VerifyPasswordChecked(Times.Never());
    }
}
