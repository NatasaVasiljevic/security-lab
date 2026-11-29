using System.Data.Common;
using Moq;
using Platform.Api.Enums.Identity;
using Platform.Audit.Contracts;
using Platform.Identity.Entities;
using Platform.Identity.Enums;

namespace Platform.Identity.Tests.Services.Mfa;

/// <summary>IDN-06 enrollment (EnrollAsync): who may start it and what is stored.</summary>
[TestFixture]
[Category("US-17")]
public sealed class MfaServiceEnrollTests : MfaServiceTestBase
{
    [Test]
    public async Task Enroll_WithoutToken_IsUnauthorized_AndWritesNoAudit()
    {
        var result = await _service.EnrollAsync(null, "corr-1", CancellationToken.None);

        Assert.That(result.Outcome, Is.EqualTo(MfaOutcome.Unauthorized));
        Assert.That(result.Uri, Is.Null);
        Assert.That(_auditWrites, Is.Empty);
    }

    [Test]
    [Category("US-14")]
    public async Task Enroll_WithActiveSessionPastItsActivityTimeout_IsUnauthorized_AndWritesNoAudit()
    {
        // Arrange
        // Within its absolute lifetime, but its last request was longer ago than the activity timeout.
        SetupSession(idleFor: TimeSpan.FromMinutes(_sessionOptions.Value.ActivityTimeoutMinutes));

        // Act
        var result = await _service.EnrollAsync(Token, "corr-idle", CancellationToken.None);

        // Assert
        Assert.That(result.Outcome, Is.EqualTo(MfaOutcome.Unauthorized));
        Assert.That(result.Uri, Is.Null);
        Assert.That(_auditWrites, Is.Empty);
    }

    [Test]
    public async Task Enroll_WithMfaPendingSession_IsUnauthorized()
    {
        SetupSession(AuthLevel.MfaPending);

        var result = await _service.EnrollAsync(Token, "corr-2", CancellationToken.None);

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
    public async Task Enroll_WhenMfaIsAlreadyEnabled_ReturnsConflict_AndDoesNotReplaceSecret()
    {
        SetupSession();
        var credentials = new MfaCredentials(UserId)
        {
            MfaEnabled = true,
            TotpSecretCiphertext = "existing-ciphertext",
            TotpSecretKeyVersion = 1
        };
        _credentials.Setup(store => store.GetAsync(UserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(credentials);

        var result = await _service.EnrollAsync(Token, "corr-3", CancellationToken.None);

        Assert.That(result.Outcome, Is.EqualTo(MfaOutcome.AlreadyEnabled));
        Assert.That(result.Uri, Is.Null);
        VerifyCreatePending(Times.Never());
        Assert.That(_auditWrites, Is.Empty);
    }

    [Test]
    public async Task Enroll_WithActiveSession_CreatesPendingEnrollment_AndReturnsTotpUri()
    {
        SetupSession();
        _credentials.Setup(store => store.GetAsync(UserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((MfaCredentials?)null);
        _credentials.Setup(store => store.GetEmailAsync(UserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync("student@example.test");

        var result = await _service.EnrollAsync(Token, "corr-success", CancellationToken.None);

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
    public async Task Enroll_WithUnexpiredPendingEnrollment_IsRejected()
    {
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

        var result = await _service.EnrollAsync(Token, "corr-4", CancellationToken.None);

        Assert.That(result.Outcome, Is.EqualTo(MfaOutcome.EnrollmentPending));
        Assert.That(result.Uri, Is.Null);
        VerifyCreatePending(Times.Once());
        VerifyCommitted(false);
    }

    // IDN-03 and IDN-07: the session and the account are checked again under a lock in the writing transaction.
    [Test]
    public async Task Enroll_WhenSessionOrAccountIsNoLongerActiveAtTheWrite_IsUnauthorized_AndStoresNothing()
    {
        SetupSession();
        _credentials.Setup(store => store.GetAsync(UserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((MfaCredentials?)null);
        _credentials.Setup(store => store.GetEmailAsync(UserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync("student@example.test");
        _work.Setup(work => work.TryLockActiveSessionAsync(
                It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<AuthLevel>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        var result = await _service.EnrollAsync(Token, "corr-enroll-blocked", CancellationToken.None);

        Assert.That(result.Outcome, Is.EqualTo(MfaOutcome.Unauthorized));
        Assert.That(result.Uri, Is.Null);
        VerifyLockedSession(AuthLevel.Active);
        VerifyCreatePending(Times.Never());
        VerifyCommitted(false);
        Assert.That(_auditWrites, Is.Empty);
    }

    [Test]
    public async Task Enroll_WhenTheDatabaseFails_ReturnsUnavailable()
    {
        SetupSession();
        _credentials.Setup(store => store.GetAsync(UserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((MfaCredentials?)null);
        _credentials.Setup(store => store.GetEmailAsync(UserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync("student@example.test");
        _work.Setup(work => work.TryCreatePendingAsync(
                It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<DateTimeOffset>(),
                It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new Microsoft.EntityFrameworkCore.DbUpdateException("storage failed"));

        var result = await _service.EnrollAsync(Token, "corr-db-down", CancellationToken.None);

        Assert.That(result.Outcome, Is.EqualTo(MfaOutcome.Unavailable));
        Assert.That(result.Uri, Is.Null);
        Assert.That(_auditWrites, Is.Empty);
    }
}
