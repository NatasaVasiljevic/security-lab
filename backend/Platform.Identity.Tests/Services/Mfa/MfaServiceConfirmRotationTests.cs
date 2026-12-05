using System.Data.Common;
using Moq;
using OtpNet;
using Platform.Audit.Contracts;
using Platform.Identity.Entities;
using Platform.Identity.Enums.Mfa;
using Platform.Identity.Helpers.Mfa;

namespace Platform.Identity.Tests.Services.Mfa;

/// <summary>
/// IDN-06 / IDN-11: ConfirmEnrollAsync enables MFA and rotates the session in one transaction. Either both are
/// committed, or nothing is: no compensation, the transaction is left without a commit.
/// </summary>
[TestFixture]
[Category("US-17")]
public sealed class MfaServiceConfirmRotationTests : MfaServiceTestBase
{
    [Test]
    public async Task ConfirmEnroll_WithCurrentCode_ShouldRotateInTheTransactionBeforeTheCommit_AndReturnTheRotatedSession()
    {
        // Arrange
        var (code, _) = ArrangeValidConfirmation();
        var steps = new List<string>();
        _rotation.Setup(rotation => rotation.RotateInTransactionAsync(
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<DbTransaction>(),
                It.IsAny<CancellationToken>()))
            .Callback(() => steps.Add("rotate"))
            .ReturnsAsync(_rotatedSession);
        _work.Setup(work => work.CommitAsync(It.IsAny<CancellationToken>()))
            .Callback(() => steps.Add("commit"))
            .Returns(Task.CompletedTask);

        // Act
        var (outcome, session) = await _service.ConfirmEnrollAsync(Token, code, "corr-rotate", CancellationToken.None);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(outcome, Is.EqualTo(MfaOutcome.Success));
            Assert.That(session, Is.SameAs(_rotatedSession));
            Assert.That(steps, Is.EqualTo(new[] { "rotate", "commit" }));
            Assert.That(_auditWrites.Single().Transaction, Is.SameAs(_transaction),
                "auth.mfa.enabled is written in the same transaction as the rotation");
        });
        VerifyRotatedInTransaction(Times.Once());
        VerifyCommitted(true);
    }

    [Test]
    public async Task ConfirmEnroll_WhenTheRotationIsRefused_ShouldReturnSessionRotationFailed_AndNotCommit()
    {
        // Arrange
        var (code, _) = ArrangeValidConfirmation();
        SetupRotation(null);

        // Act
        var (outcome, session) = await _service.ConfirmEnrollAsync(Token, code, "corr-refused", CancellationToken.None);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(outcome, Is.EqualTo(MfaOutcome.SessionRotationFailed));
            Assert.That(session, Is.Null);
        });
        VerifyConfirm(Times.Once());
        VerifyRotatedInTransaction(Times.Once());
        VerifyCommitted(false);
        VerifyDisposed();
    }

    [Test]
    public async Task ConfirmEnroll_WhenTheRotationIsRefused_ShouldRecordTheRefusalOutsideTheTransaction()
    {
        // Arrange
        var (code, _) = ArrangeValidConfirmation();
        SetupRotation(null);

        // Act
        await _service.ConfirmEnrollAsync(Token, code, "corr-refused-audit", CancellationToken.None);

        // Assert
        // The auth.mfa.enabled Success record was written in the rolled-back transaction; the refusal is the only
        // record that is not in it.
        var refusal = _auditWrites.Single(write => write.Transaction is null);
        Assert.Multiple(() =>
        {
            Assert.That(refusal.Draft.EventType, Is.EqualTo(AuditEventTypes.AuthMfaEnabled));
            Assert.That(refusal.Draft.Outcome, Is.EqualTo(AuditOutcome.Failure));
            Assert.That(refusal.Draft.Details,
                Is.EqualTo(new Dictionary<string, string> { ["reasonCode"] = "session_rotation_failed" }));
            Assert.That(new Platform.Audit.Application.AuditDraftValidator().Validate(refusal.Draft, refusal.Context),
                Is.EqualTo(AuditRejectionCode.None));
        });
    }

    [Test]
    public async Task ConfirmEnroll_WhenTheRotationFailsInTheDatabase_ShouldReturnUnavailable_AndNotCommit()
    {
        // Arrange
        var (code, _) = ArrangeValidConfirmation();
        _rotation.Setup(rotation => rotation.RotateInTransactionAsync(
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<DbTransaction>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new Mock<DbException>().Object);

        // Act
        var (outcome, session) = await _service.ConfirmEnrollAsync(Token, code, "corr-db-down", CancellationToken.None);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(outcome, Is.EqualTo(MfaOutcome.Unavailable));
            Assert.That(session, Is.Null);
        });
        VerifyCommitted(false);
        VerifyDisposed();
    }

    [Test]
    public async Task ConfirmEnroll_WhenTheMfaAuditIsNotRecorded_ShouldNotRotate_AndNotCommit()
    {
        // Arrange
        var (code, _) = ArrangeValidConfirmation();
        SetupAuditResults(transactional: AuditWriteResult.Unavailable());

        // Act
        var (outcome, _) = await _service.ConfirmEnrollAsync(Token, code, "corr-audit-down", CancellationToken.None);

        // Assert
        Assert.That(outcome, Is.EqualTo(MfaOutcome.Unavailable));
        VerifyRotatedInTransaction(Times.Never());
        VerifyCommitted(false);
    }

    [Test]
    public async Task ConfirmEnroll_WhenMfaIsAlreadyEnabled_ShouldReturnAlreadyEnabled_AndNotRotate()
    {
        // Arrange
        SetupSession();
        _credentials.Setup(store => store.GetAsync(UserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MfaCredentials(UserId) { MfaEnabled = true });

        // Act
        var (outcome, session) = await _service.ConfirmEnrollAsync(Token, "123456", "corr-enabled", CancellationToken.None);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(outcome, Is.EqualTo(MfaOutcome.AlreadyEnabled));
            Assert.That(session, Is.Null);
        });
        _credentials.Verify(store => store.BeginAsync(It.IsAny<CancellationToken>()), Times.Never);
        VerifyRotatedInTransaction(Times.Never());
        VerifyAuditDoesNotContainSecret("already_enabled");
    }

    [Test]
    public async Task ConfirmEnroll_WhenTheSessionIsNoLongerActiveAtTheWrite_ShouldNotRotate()
    {
        // Arrange
        var (code, _) = ArrangeValidConfirmation();
        _work.Setup(work => work.TryLockActiveSessionAsync(
                It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<Platform.Identity.Enums.AuthLevel>(),
                It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        // Act
        var (outcome, _) = await _service.ConfirmEnrollAsync(Token, code, "corr-inactive", CancellationToken.None);

        // Assert
        Assert.That(outcome, Is.EqualTo(MfaOutcome.SessionInvalid));
        VerifyRotatedInTransaction(Times.Never());
        VerifyCommitted(false);
    }

    private (string Code, string Secret) ArrangeValidConfirmation()
    {
        var current = DateTimeOffset.UtcNow;
        var secret = TotpHelpers.GenerateSecret();
        SetupConfirmation(secret, current);
        return (new Totp(Base32Encoding.ToBytes(secret)).ComputeTotp(current.UtcDateTime), secret);
    }
}
