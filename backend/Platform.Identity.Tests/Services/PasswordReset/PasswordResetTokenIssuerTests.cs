using Microsoft.Extensions.Logging;
using Moq;
using Platform.Identity.Enums.PasswordReset;
using Platform.Identity.Models.PasswordReset;
using Platform.Identity.Services.PasswordReset;

namespace Platform.Identity.Tests.Services.PasswordReset;

[TestFixture]
[Category("IDN-04")]
public sealed class PasswordResetTokenIssuerTests
    : PasswordResetTokenIssuerTestBase
{
    [Test]
    public async Task IssueAsync_EmptyAccountId_ShouldPerformNoOperations()
    {
        // Arrange
        PasswordResetTokenIssuer issuer = CreateIssuer();

        // Act
        await issuer.IssueAsync(Guid.Empty);

        // Assert
        Generator.VerifyNoOtherCalls();
        Clock.VerifyNoOtherCalls();
        VerifyNoPersistenceOrDelivery();
        Logger.VerifyNoOtherCalls();
    }

    [Test]
    public async Task IssueAsync_HashGenerationFails_ShouldNotPersistOrSend()
    {
        // Arrange
        string hash = string.Empty;

        Generator
            .Setup(generator =>
                generator.TryComputeHash(RawToken, out hash))
            .Returns(false);

        PasswordResetTokenIssuer issuer = CreateIssuer();

        // Act
        await issuer.IssueAsync(AccountId);

        // Assert
        VerifyNoPersistenceOrDelivery();
        Clock.VerifyNoOtherCalls();

        VerifyWarning(
            "Password reset token generation failed.");
    }

    [TestCase("")]
    [TestCase(" ")]
    [TestCase("invalid-hash")]
    public async Task IssueAsync_InvalidHash_ShouldNotPersistOrSend(
        string invalidHash)
    {
        // Arrange
        Generator
            .Setup(generator =>
                generator.TryComputeHash(
                    RawToken,
                    out invalidHash))
            .Returns(true);

        PasswordResetTokenIssuer issuer = CreateIssuer();

        // Act
        await issuer.IssueAsync(AccountId);

        // Assert
        VerifyNoPersistenceOrDelivery();

        VerifyWarning(
            "Password reset token creation failed.");
    }

    [TestCase(63, 'A')]
    [TestCase(65, 'A')]
    [TestCase(64, 'a')]
    [TestCase(64, 'G')]
    public async Task IssueAsync_InvalidHashFormat_ShouldNotPersistOrSend(
        int length,
        char character)
    {
        // Arrange
        string hash = new(character, length);

        Generator
            .Setup(generator =>
                generator.TryComputeHash(RawToken, out hash))
            .Returns(true);

        PasswordResetTokenIssuer issuer = CreateIssuer();

        // Act
        await issuer.IssueAsync(AccountId);

        // Assert
        VerifyNoPersistenceOrDelivery();

        VerifyWarning(
            "Password reset token creation failed.");
    }

    [Test]
    public async Task IssueAsync_DefaultClockValue_ShouldNotPersistOrSend()
    {
        // Arrange
        Clock
            .Setup(clock => clock.GetUtcNow())
            .Returns(default(DateTimeOffset));

        PasswordResetTokenIssuer issuer = CreateIssuer();

        // Act
        await issuer.IssueAsync(AccountId);

        // Assert
        VerifyNoPersistenceOrDelivery();

        VerifyWarning(
            "Password reset token lifetime is invalid.");
    }

    [TestCase(0)]
    [TestCase(1)]
    [TestCase(29)]
    [TestCase(30)]
    public async Task IssueAsync_UnsafeLifetimeBoundary_ShouldNotPersistOrSend(
        int minutesFromMaximum)
    {
        // Arrange
        Clock
            .Setup(clock => clock.GetUtcNow())
            .Returns(
                DateTimeOffset.MaxValue
                    .AddMinutes(-minutesFromMaximum));

        PasswordResetTokenIssuer issuer = CreateIssuer();

        // Act
        await issuer.IssueAsync(AccountId);

        // Assert
        VerifyNoPersistenceOrDelivery();

        VerifyWarning(
            "Password reset token lifetime is invalid.");
    }

    [Test]
    public async Task IssueAsync_ValidAccount_ShouldPersistHashAndSendRawToken()
    {
        // Arrange
        SetupSave(true);

        SetupDelivery(
            PasswordResetLinkDeliveryResult.Delivered());

        PasswordResetTokenIssuer issuer = CreateIssuer();

        // Act
        await issuer.IssueAsync(AccountId);

        // Assert
        VerifySave();
        VerifyDelivery();

        string hash = TokenHash;

        Generator.Verify(
            generator => generator.GenerateToken(),
            Times.Once());

        Generator.Verify(
            generator =>
                generator.TryComputeHash(RawToken, out hash),
            Times.Once());

        Generator.VerifyNoOtherCalls();

        Clock.Verify(
            clock => clock.GetUtcNow(),
            Times.Exactly(2));

        Logger.VerifyNoOtherCalls();
    }

    [Test]
    public async Task IssueAsync_NonUtcClockValue_ShouldPersistUtcTimestamps()
    {
        // Arrange
        DateTimeOffset nonUtcTime =
            Now.ToOffset(TimeSpan.FromHours(2));

        Clock
            .Setup(clock => clock.GetUtcNow())
            .Returns(nonUtcTime);

        SetupSave(true);

        SetupDelivery(
            PasswordResetLinkDeliveryResult.Delivered());

        PasswordResetTokenIssuer issuer = CreateIssuer();

        // Act
        await issuer.IssueAsync(AccountId);

        // Assert
        VerifySave();
        VerifyDelivery();
        Logger.VerifyNoOtherCalls();
    }

    [Test]
    public async Task IssueAsync_ValidAccount_ShouldCompletePersistenceBeforeDelivery()
    {
        // Arrange
        TaskCompletionSource<bool> saveStarted =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        TaskCompletionSource<bool> saveCompleted =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        Store
            .Setup(store => store.TrySaveAsync(
                It.IsAny<PasswordResetToken>(),
                CancellationToken.None))
            .Returns(() =>
            {
                saveStarted.TrySetResult(true);

                return saveCompleted.Task;
            });

        SetupDelivery(
            PasswordResetLinkDeliveryResult.Delivered());

        PasswordResetTokenIssuer issuer = CreateIssuer();

        // Act
        Task issuance = issuer.IssueAsync(AccountId);

        try
        {
            await saveStarted.Task.WaitAsync(
                TimeSpan.FromSeconds(10));

            // Assert
            Sender.VerifyNoOtherCalls();

            Assert.That(issuance.IsCompleted, Is.False);
        }
        finally
        {
            saveCompleted.TrySetResult(true);

            await issuance.WaitAsync(
                TimeSpan.FromSeconds(10));
        }

        VerifySave();
        VerifyDelivery();
    }

    [Test]
    public async Task IssueAsync_PersistenceRejected_ShouldNotSend()
    {
        // Arrange
        SetupSave(false);

        PasswordResetTokenIssuer issuer = CreateIssuer();

        // Act
        await issuer.IssueAsync(AccountId);

        // Assert
        VerifySave();

        Sender.VerifyNoOtherCalls();

        VerifyWarning(
            "Password reset token could not be persisted.");
    }

    [Test]
    public async Task IssueAsync_PersistenceFails_ShouldNotSend()
    {
        // Arrange
        Store
            .Setup(store => store.TrySaveAsync(
                It.IsAny<PasswordResetToken>(),
                CancellationToken.None))
            .ThrowsAsync(
                new InvalidOperationException(
                    "Simulated persistence failure"));

        PasswordResetTokenIssuer issuer = CreateIssuer();

        // Act
        await issuer.IssueAsync(AccountId);

        // Assert
        VerifySave();

        Sender.VerifyNoOtherCalls();

        VerifyWarning(
            "Password reset token issuance could not be completed.");
    }

    [TestCase(30)]
    [TestCase(31)]
    public async Task IssueAsync_TokenExpiresDuringPersistence_ShouldNotSend(
        int elapsedMinutes)
    {
        // Arrange
        Clock
            .SetupSequence(clock => clock.GetUtcNow())
            .Returns(Now)
            .Returns(Now.AddMinutes(elapsedMinutes));

        SetupSave(true);

        PasswordResetTokenIssuer issuer = CreateIssuer();

        // Act
        await issuer.IssueAsync(AccountId);

        // Assert
        VerifySave();

        Sender.VerifyNoOtherCalls();

        VerifyWarning(
            "Password reset token expired before delivery.");
    }

    [TestCase(PasswordResetLinkDeliveryOutcome.Failed)]
    [TestCase(PasswordResetLinkDeliveryOutcome.InvalidRequest)]
    [TestCase(PasswordResetLinkDeliveryOutcome.InvalidConfiguration)]
    [TestCase(PasswordResetLinkDeliveryOutcome.RecipientUnavailable)]
    [TestCase(PasswordResetLinkDeliveryOutcome.TokenExpired)]
    [TestCase(PasswordResetLinkDeliveryOutcome.DeliveryFailed)]
    [TestCase(PasswordResetLinkDeliveryOutcome.TimedOut)]
    [TestCase((PasswordResetLinkDeliveryOutcome)999)]
    public async Task IssueAsync_UnsuccessfulDelivery_ShouldLogWarningWithoutRetry(
        PasswordResetLinkDeliveryOutcome outcome)
    {
        // Arrange
        SetupSave(true);

        SetupDelivery(
            new PasswordResetLinkDeliveryResult(outcome));

        PasswordResetTokenIssuer issuer = CreateIssuer();

        // Act
        await issuer.IssueAsync(AccountId);

        // Assert
        VerifySave();
        VerifyDelivery();

        VerifyWarning(
            "Password reset link delivery was unsuccessful.");
    }

    [Test]
    public async Task IssueAsync_DeliveryThrows_ShouldCompleteWithoutRetry()
    {
        // Arrange
        SetupSave(true);

        Sender
            .Setup(sender => sender.SendAsync(
                AccountId,
                RawToken,
                Now.Add(TokenLifetime),
                CancellationToken.None))
            .ThrowsAsync(
                new InvalidOperationException(
                    "Simulated delivery failure"));

        PasswordResetTokenIssuer issuer = CreateIssuer();

        // Act
        await issuer.IssueAsync(AccountId);

        // Assert
        VerifySave();
        VerifyDelivery();

        VerifyWarning(
            "Password reset token issuance could not be completed.");
    }

    [Test]
    public async Task IssueAsync_GeneratorThrows_ShouldNotPersistOrSend()
    {
        // Arrange
        Generator
            .Setup(generator => generator.GenerateToken())
            .Throws(
                new InvalidOperationException(
                    "Simulated generation failure"));

        PasswordResetTokenIssuer issuer = CreateIssuer();

        // Act
        await issuer.IssueAsync(AccountId);

        // Assert
        VerifyNoPersistenceOrDelivery();

        VerifyWarning(
            "Password reset token issuance could not be completed.");
    }

    [Test]
    public async Task IssueAsync_HasherThrows_ShouldNotPersistOrSend()
    {
        // Arrange
        string hash = TokenHash;

        Generator
            .Setup(generator =>
                generator.TryComputeHash(RawToken, out hash))
            .Throws(
                new InvalidOperationException(
                    "Simulated hashing failure"));

        PasswordResetTokenIssuer issuer = CreateIssuer();

        // Act
        await issuer.IssueAsync(AccountId);

        // Assert
        VerifyNoPersistenceOrDelivery();

        VerifyWarning(
            "Password reset token issuance could not be completed.");
    }

    [Test]
    public async Task IssueAsync_ClockThrows_ShouldNotPersistOrSend()
    {
        // Arrange
        Clock
            .Setup(clock => clock.GetUtcNow())
            .Throws(
                new InvalidOperationException(
                    "Simulated clock failure"));

        PasswordResetTokenIssuer issuer = CreateIssuer();

        // Act
        await issuer.IssueAsync(AccountId);

        // Assert
        VerifyNoPersistenceOrDelivery();

        VerifyWarning(
            "Password reset token issuance could not be completed.");
    }

    [Test]
    public async Task IssueAsync_PreCancelledRequest_ShouldPropagateCancellation()
    {
        // Arrange
        using CancellationTokenSource cancellation = new();

        cancellation.Cancel();

        PasswordResetTokenIssuer issuer = CreateIssuer();

        // Act & Assert
        await Assert.ThrowsAsync<OperationCanceledException>(
            async () =>
            {
                await issuer.IssueAsync(
                    AccountId,
                    cancellation.Token);
            });

        Generator.VerifyNoOtherCalls();
        Clock.VerifyNoOtherCalls();
        VerifyNoPersistenceOrDelivery();
        Logger.VerifyNoOtherCalls();
    }

    [Test]
    public async Task IssueAsync_CancelledDuringGeneration_ShouldNotPersistOrSend()
    {
        // Arrange
        using CancellationTokenSource cancellation = new();

        Generator
            .Setup(generator => generator.GenerateToken())
            .Returns(() =>
            {
                cancellation.Cancel();

                return RawToken;
            });

        PasswordResetTokenIssuer issuer = CreateIssuer();

        // Act & Assert
        await Assert.ThrowsAsync<OperationCanceledException>(
            async () =>
            {
                await issuer.IssueAsync(
                    AccountId,
                    cancellation.Token);
            });

        VerifyNoPersistenceOrDelivery();
    }

    [Test]
    public async Task IssueAsync_CancelledDuringPersistence_ShouldPropagateCancellation()
    {
        // Arrange
        using CancellationTokenSource cancellation = new();

        CancellationToken token = cancellation.Token;

        Store
            .Setup(store => store.TrySaveAsync(
                It.IsAny<PasswordResetToken>(),
                token))
            .Returns(() =>
            {
                cancellation.Cancel();

                return Task.FromCanceled<bool>(token);
            });

        PasswordResetTokenIssuer issuer = CreateIssuer();

        // Act
        bool cancellationPropagated = false;

        try
        {
            await issuer.IssueAsync(AccountId, token);
        }
        catch (OperationCanceledException exception)
            when (exception.CancellationToken == token)
        {
            cancellationPropagated = true;
        }

        // Assert
        Assert.That(cancellationPropagated, Is.True);

        VerifySave(token);
        Sender.VerifyNoOtherCalls();
    }

    [Test]
    public async Task IssueAsync_CancelledAfterSuccessfulPersistence_ShouldNotSend()
    {
        // Arrange
        using CancellationTokenSource cancellation = new();

        CancellationToken token = cancellation.Token;

        Store
            .Setup(store => store.TrySaveAsync(
                It.IsAny<PasswordResetToken>(),
                token))
            .Returns(() =>
            {
                cancellation.Cancel();

                return Task.FromResult(true);
            });

        PasswordResetTokenIssuer issuer = CreateIssuer();

        // Act & Assert
        await Assert.ThrowsAsync<OperationCanceledException>(
            async () =>
            {
                await issuer.IssueAsync(AccountId, token);
            });

        VerifySave(token);
        Sender.VerifyNoOtherCalls();
    }

    [Test]
    public async Task IssueAsync_PersistenceFailsAfterCancellation_ShouldPropagateCancellation()
    {
        // Arrange
        using CancellationTokenSource cancellation = new();

        CancellationToken token = cancellation.Token;

        Store
            .Setup(store => store.TrySaveAsync(
                It.IsAny<PasswordResetToken>(),
                token))
            .Returns(() =>
            {
                cancellation.Cancel();

                return Task.FromException<bool>(
                    new InvalidOperationException(
                        "Persistence failed during cancellation"));
            });

        PasswordResetTokenIssuer issuer = CreateIssuer();

        // Act & Assert
        await Assert.ThrowsAsync<OperationCanceledException>(
            async () =>
            {
                await issuer.IssueAsync(AccountId, token);
            });

        VerifySave(token);
        Sender.VerifyNoOtherCalls();
    }

    [Test]
    public async Task IssueAsync_CancelledDuringDelivery_ShouldPropagateCancellation()
    {
        // Arrange
        using CancellationTokenSource cancellation = new();

        CancellationToken token = cancellation.Token;

        SetupSave(true, token);

        Sender
            .Setup(sender => sender.SendAsync(
                AccountId,
                RawToken,
                Now.Add(TokenLifetime),
                token))
            .Returns(() =>
            {
                cancellation.Cancel();

                return Task.FromCanceled<
                    PasswordResetLinkDeliveryResult>(token);
            });

        PasswordResetTokenIssuer issuer = CreateIssuer();

        // Act
        bool cancellationPropagated = false;

        try
        {
            await issuer.IssueAsync(AccountId, token);
        }
        catch (OperationCanceledException exception)
            when (exception.CancellationToken == token)
        {
            cancellationPropagated = true;
        }

        // Assert
        Assert.That(cancellationPropagated, Is.True);

        VerifySave(token);
        VerifyDelivery(token);
    }

    [Test]
    public async Task IssueAsync_DeliveryFailsAfterCancellation_ShouldPropagateCancellation()
    {
        // Arrange
        using CancellationTokenSource cancellation = new();

        CancellationToken token = cancellation.Token;

        SetupSave(true, token);

        Sender
            .Setup(sender => sender.SendAsync(
                AccountId,
                RawToken,
                Now.Add(TokenLifetime),
                token))
            .Returns(() =>
            {
                cancellation.Cancel();

                return Task.FromException<
                    PasswordResetLinkDeliveryResult>(
                    new InvalidOperationException(
                        "Delivery failed during cancellation"));
            });

        PasswordResetTokenIssuer issuer = CreateIssuer();

        // Act & Assert
        await Assert.ThrowsAsync<OperationCanceledException>(
            async () =>
            {
                await issuer.IssueAsync(AccountId, token);
            });

        VerifySave(token);
        VerifyDelivery(token);
    }

    [Test]
    public async Task IssueAsync_DeliveredBeforeCancellation_ShouldNotRetry()
    {
        // Arrange
        using CancellationTokenSource cancellation = new();

        CancellationToken token = cancellation.Token;

        SetupSave(true, token);

        Sender
            .Setup(sender => sender.SendAsync(
                AccountId,
                RawToken,
                Now.Add(TokenLifetime),
                token))
            .Returns(() =>
            {
                cancellation.Cancel();

                return Task.FromResult(
                    PasswordResetLinkDeliveryResult.Delivered());
            });

        PasswordResetTokenIssuer issuer = CreateIssuer();

        // Act
        await issuer.IssueAsync(AccountId, token);

        // Assert
        VerifySave(token);
        VerifyDelivery(token);
        Logger.VerifyNoOtherCalls();
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task IssueAsync_DependencyExceptionContainsSecrets_ShouldLogWithoutSecrets(
        bool persistenceFailure)
    {
        // Arrange
        string sensitiveMessage =
            $"{RawToken} {TokenHash} {AccountId}";

        InvalidOperationException exception =
            new(sensitiveMessage);

        if (persistenceFailure)
        {
            Store
                .Setup(store => store.TrySaveAsync(
                    It.IsAny<PasswordResetToken>(),
                    CancellationToken.None))
                .ThrowsAsync(exception);
        }
        else
        {
            SetupSave(true);

            Sender
                .Setup(sender => sender.SendAsync(
                    AccountId,
                    RawToken,
                    Now.Add(TokenLifetime),
                    CancellationToken.None))
                .ThrowsAsync(exception);
        }

        PasswordResetTokenIssuer issuer = CreateIssuer();

        // Act
        await issuer.IssueAsync(AccountId);

        // Assert
        VerifyWarning(
            "Password reset token issuance could not be completed.");

        Assert.That(Logger.Invocations.Count, Is.EqualTo(1));

        foreach (Moq.IInvocation invocation in Logger.Invocations)
        {
            Assert.That(
                invocation.Method.Name,
                Is.EqualTo(nameof(ILogger.Log)));

            string message =
                Convert.ToString(invocation.Arguments[2])
                ?? string.Empty;

            Assert.Multiple(() =>
            {
                Assert.That(
                    message,
                    Does.Not.Contain(RawToken));

                Assert.That(
                    message,
                    Does.Not.Contain(TokenHash));

                Assert.That(
                    message,
                    Does.Not.Contain(AccountId.ToString()));

                Assert.That(
                    invocation.Arguments[3],
                    Is.Null);
            });
        }

        VerifySave();

        if (persistenceFailure)
        {
            Sender.VerifyNoOtherCalls();
        }
        else
        {
            VerifyDelivery();
        }
    }
}