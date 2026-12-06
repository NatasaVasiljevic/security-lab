using Moq;
using Platform.Identity.Models.Credentials;
using Platform.Identity.Services.Credentials;

namespace Platform.Identity.Tests.Services.Credentials;

[TestFixture]
[Category("IDN-04")]
public sealed class PasswordChangeServiceTests
    : PasswordChangeServiceTestBase
{
    [Test]
    public async Task ChangePasswordForSessionAsync_ValidRequest_ShouldReturnSuccess()
    {
        // Arrange
        SetupValidPassword();

        SetupStore(
            PasswordChangeOutcome.Success);

        PasswordChangeService service =
            CreateService();

        // Act
        PasswordChangeResult result =
            await service.ChangePasswordForSessionAsync(
                AccountId,
                SessionHandle,
                CurrentPassword,
                NewPassword);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(
                result.Outcome,
                Is.EqualTo(
                    PasswordChangeOutcome.Success));

            Assert.That(
                result.IsSuccessful,
                Is.True);
        });

        VerifyValidPassword();

        VerifyStore();

        Logger.VerifyNoOtherCalls();
    }

    [Test]
    public async Task ChangePasswordForSessionAsync_EmptyAccountId_ShouldRejectWithoutCallingDependencies()
    {
        // Arrange
        PasswordChangeService service =
            CreateService();

        // Act
        PasswordChangeResult result =
            await service.ChangePasswordForSessionAsync(
                Guid.Empty,
                SessionHandle,
                CurrentPassword,
                NewPassword);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(
                result.Outcome,
                Is.EqualTo(
                    PasswordChangeOutcome.NotAuthenticated));

            Assert.That(
                result.IsSuccessful,
                Is.False);
        });

        Policy.VerifyNoOtherCalls();

        Store.VerifyNoOtherCalls();

        Logger.VerifyNoOtherCalls();
    }

    [TestCase("")]
    [TestCase("oversized")]
    public async Task ChangePasswordForSessionAsync_InvalidCurrentPasswordFormat_ShouldRejectWithoutCallingStore(
        string passwordValue)
    {
        // Arrange
        string password =
            passwordValue == "oversized"
                ? new string(
                    'A',
                    CredentialVerifier.MaxPasswordLength + 1)
                : passwordValue;

        PasswordChangeService service =
            CreateService();

        // Act
        PasswordChangeResult result =
            await service.ChangePasswordForSessionAsync(
                AccountId,
                SessionHandle,
                password,
                NewPassword);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(
                result.Outcome,
                Is.EqualTo(
                    PasswordChangeOutcome.InvalidCurrentPassword));

            Assert.That(
                result.IsSuccessful,
                Is.False);
        });

        Policy.VerifyNoOtherCalls();

        Store.VerifyNoOtherCalls();

        Logger.VerifyNoOtherCalls();
    }

    [TestCase(1)]
    [TestCase(127)]
    [TestCase(128)]
    public async Task ChangePasswordForSessionAsync_CurrentPasswordWithinLengthLimit_ShouldDelegateVerification(
        int length)
    {
        // Arrange
        string currentPassword =
            new('A', length);

        SetupValidPassword();

        Store
            .Setup(value => value.TryChangeForSessionAsync(
                AccountId,
                SessionHandle,
                currentPassword,
                NewPassword,
                CancellationToken.None))
            .ReturnsAsync(
                PasswordChangeOutcome.InvalidCurrentPassword);

        PasswordChangeService service =
            CreateService();

        // Act
        PasswordChangeResult result =
            await service.ChangePasswordForSessionAsync(
                AccountId,
                SessionHandle,
                currentPassword,
                NewPassword);

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                PasswordChangeOutcome.InvalidCurrentPassword));

        VerifyValidPassword();

        Store.Verify(
            value => value.TryChangeForSessionAsync(
                AccountId,
                SessionHandle,
                currentPassword,
                NewPassword,
                CancellationToken.None),
            Times.Once());

        Store.VerifyNoOtherCalls();

        Logger.VerifyNoOtherCalls();
    }

    [TestCase("")]
    [TestCase("weak")]
    [TestCase("123456789012")]
    [TestCase("passwordpassword")]
    [TestCase("oversized")]
    public async Task ChangePasswordForSessionAsync_InvalidNewPassword_ShouldRejectWithoutCallingStore(
        string passwordValue)
    {
        // Arrange
        string password =
            passwordValue == "oversized"
                ? new string(
                    'A',
                    PasswordPolicy.MaxLength + 1)
                : passwordValue;

        PasswordPolicy realPolicy =
            new();

        IReadOnlyList<string> errors =
            realPolicy.Check(password);

        Assert.That(
            errors,
            Is.Not.Empty);

        Policy
            .Setup(value =>
                value.Check(password))
            .Returns(errors);

        PasswordChangeService service =
            CreateService();

        // Act
        PasswordChangeResult result =
            await service.ChangePasswordForSessionAsync(
                AccountId,
                SessionHandle,
                CurrentPassword,
                password);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(
                result.Outcome,
                Is.EqualTo(
                    PasswordChangeOutcome.InvalidNewPassword));

            Assert.That(
                result.IsSuccessful,
                Is.False);
        });

        Policy.Verify(
            value => value.Check(password),
            Times.Once());

        Policy.VerifyNoOtherCalls();

        Store.VerifyNoOtherCalls();

        Logger.VerifyNoOtherCalls();
    }

    [TestCase(PasswordChangeOutcome.Failed)]
    [TestCase(PasswordChangeOutcome.NotAuthenticated)]
    [TestCase(PasswordChangeOutcome.InvalidCurrentPassword)]
    [TestCase(PasswordChangeOutcome.InvalidNewPassword)]
    public async Task ChangePasswordForSessionAsync_StoreRejectsRequest_ShouldPreserveOutcome(
        PasswordChangeOutcome outcome)
    {
        // Arrange
        SetupValidPassword();

        SetupStore(outcome);

        PasswordChangeService service =
            CreateService();

        // Act
        PasswordChangeResult result =
            await service.ChangePasswordForSessionAsync(
                AccountId,
                SessionHandle,
                CurrentPassword,
                NewPassword);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(
                result.Outcome,
                Is.EqualTo(outcome));

            Assert.That(
                result.IsSuccessful,
                Is.False);
        });

        VerifyValidPassword();

        VerifyStore();

        Logger.VerifyNoOtherCalls();
    }

    [TestCase(-1)]
    [TestCase(5)]
    [TestCase(int.MaxValue)]
    [TestCase(int.MinValue)]
    public async Task ChangePasswordForSessionAsync_UnknownStoreOutcome_ShouldFailClosed(
        int value)
    {
        // Arrange
        SetupValidPassword();

        SetupStore(
            (PasswordChangeOutcome)value);

        PasswordChangeService service =
            CreateService();

        // Act
        PasswordChangeResult result =
            await service.ChangePasswordForSessionAsync(
                AccountId,
                SessionHandle,
                CurrentPassword,
                NewPassword);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(
                result.Outcome,
                Is.EqualTo(
                    PasswordChangeOutcome.Failed));

            Assert.That(
                result.IsSuccessful,
                Is.False);
        });

        VerifyValidPassword();

        VerifyStore();

        Logger.VerifyNoOtherCalls();
    }

    [Test]
    public async Task ChangePasswordForSessionAsync_DefaultStoreOutcome_ShouldFailClosed()
    {
        // Arrange
        SetupValidPassword();

        SetupStore(default);

        PasswordChangeService service =
            CreateService();

        // Act
        PasswordChangeResult result =
            await service.ChangePasswordForSessionAsync(
                AccountId,
                SessionHandle,
                CurrentPassword,
                NewPassword);

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                PasswordChangeOutcome.Failed));

        Assert.That(
            result.IsSuccessful,
            Is.False);

        VerifyValidPassword();

        VerifyStore();

        Logger.VerifyNoOtherCalls();
    }

    [Test]
    public async Task ChangePasswordForSessionAsync_StoreFailure_ShouldReturnGenericFailure()
    {
        // Arrange
        SetupValidPassword();

        Store
            .Setup(value => value.TryChangeForSessionAsync(
                AccountId,
                SessionHandle,
                CurrentPassword,
                NewPassword,
                CancellationToken.None))
            .ThrowsAsync(
                new InvalidOperationException(
                    "Simulated persistence failure."));

        PasswordChangeService service =
            CreateService();

        // Act
        PasswordChangeResult result =
            await service.ChangePasswordForSessionAsync(
                AccountId,
                SessionHandle,
                CurrentPassword,
                NewPassword);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(
                result.Outcome,
                Is.EqualTo(
                    PasswordChangeOutcome.Failed));

            Assert.That(
                result.IsSuccessful,
                Is.False);
        });

        VerifyValidPassword();

        VerifyStore();

        VerifyWarning();
    }

    [Test]
    public async Task ChangePasswordForSessionAsync_PolicyFailure_ShouldReturnGenericFailureWithoutCallingStore()
    {
        // Arrange
        Policy
            .Setup(value =>
                value.Check(NewPassword))
            .Throws(
                new InvalidOperationException(
                    "Simulated policy failure."));

        PasswordChangeService service =
            CreateService();

        // Act
        PasswordChangeResult result =
            await service.ChangePasswordForSessionAsync(
                AccountId,
                SessionHandle,
                CurrentPassword,
                NewPassword);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(
                result.Outcome,
                Is.EqualTo(
                    PasswordChangeOutcome.Failed));

            Assert.That(
                result.IsSuccessful,
                Is.False);
        });

        VerifyValidPassword();

        Store.VerifyNoOtherCalls();

        VerifyWarning();
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task ChangePasswordForSessionAsync_PreCancelledRequest_ShouldCancelWithoutCallingDependencies(
        bool validAccountId)
    {
        // Arrange
        using CancellationTokenSource cancellation =
            new();

        cancellation.Cancel();

        Guid accountId =
            validAccountId
                ? AccountId
                : Guid.Empty;

        PasswordChangeService service =
            CreateService();

        // Act & Assert
        await Assert.ThrowsAsync(
            Is.InstanceOf<OperationCanceledException>(),
            async () =>
            {
                await service.ChangePasswordForSessionAsync(
                    accountId,
                    SessionHandle,
                    CurrentPassword,
                    NewPassword,
                    cancellation.Token);
            });

        Policy.VerifyNoOtherCalls();

        Store.VerifyNoOtherCalls();

        Logger.VerifyNoOtherCalls();
    }

    [Test]
    public async Task ChangePasswordForSessionAsync_CancellationTokenProvided_ShouldForwardTokenToStore()
    {
        // Arrange
        using CancellationTokenSource cancellation =
            new();

        SetupValidPassword();

        SetupStore(
            PasswordChangeOutcome.Success,
            cancellation.Token);

        PasswordChangeService service =
            CreateService();

        // Act
        PasswordChangeResult result =
            await service.ChangePasswordForSessionAsync(
                AccountId,
                SessionHandle,
                CurrentPassword,
                NewPassword,
                cancellation.Token);

        // Assert
        Assert.That(
            result.IsSuccessful,
            Is.True);

        VerifyValidPassword();

        VerifyStore(
            cancellation.Token);

        Logger.VerifyNoOtherCalls();
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task ChangePasswordForSessionAsync_CancelledDuringPolicyCheck_ShouldNotCallStore(
        bool validPassword)
    {
        // Arrange
        using CancellationTokenSource cancellation =
            new();

        IReadOnlyList<string> errors =
            validPassword
                ? Array.Empty<string>()
                : new[] { "Invalid password." };

        Policy
            .Setup(value =>
                value.Check(NewPassword))
            .Returns(() =>
            {
                cancellation.Cancel();

                return errors;
            });

        PasswordChangeService service =
            CreateService();

        // Act & Assert
        await Assert.ThrowsAsync(
            Is.InstanceOf<OperationCanceledException>(),
            async () =>
            {
                await service.ChangePasswordForSessionAsync(
                    AccountId,
                    SessionHandle,
                    CurrentPassword,
                    NewPassword,
                    cancellation.Token);
            });

        VerifyValidPassword();

        Store.VerifyNoOtherCalls();

        Logger.VerifyNoOtherCalls();
    }

    [Test]
    public async Task ChangePasswordForSessionAsync_CancelledDuringStoreOperation_ShouldPropagateCancellation()
    {
        // Arrange
        using CancellationTokenSource cancellation =
            new();

        SetupValidPassword();

        Store
            .Setup(value => value.TryChangeForSessionAsync(
                AccountId,
                SessionHandle,
                CurrentPassword,
                NewPassword,
                cancellation.Token))
            .Returns(() =>
            {
                cancellation.Cancel();

                return Task.FromCanceled<PasswordChangeOutcome>(
                    cancellation.Token);
            });

        PasswordChangeService service =
            CreateService();

        // Act & Assert
        await Assert.ThrowsAsync(
            Is.InstanceOf<OperationCanceledException>(),
            async () =>
            {
                await service.ChangePasswordForSessionAsync(
                    AccountId,
                    SessionHandle,
                    CurrentPassword,
                    NewPassword,
                    cancellation.Token);
            });

        VerifyValidPassword();

        VerifyStore(
            cancellation.Token);

        Logger.VerifyNoOtherCalls();
    }

    [Test]
    public async Task ChangePasswordForSessionAsync_StoreFailsAfterCancellation_ShouldPropagateCancellation()
    {
        // Arrange
        using CancellationTokenSource cancellation =
            new();

        SetupValidPassword();

        Store
            .Setup(value => value.TryChangeForSessionAsync(
                AccountId,
                SessionHandle,
                CurrentPassword,
                NewPassword,
                cancellation.Token))
            .Returns(() =>
            {
                cancellation.Cancel();

                return Task.FromException<PasswordChangeOutcome>(
                    new InvalidOperationException(
                        "Simulated persistence failure."));
            });

        PasswordChangeService service =
            CreateService();

        // Act & Assert
        await Assert.ThrowsAsync(
            Is.InstanceOf<OperationCanceledException>(),
            async () =>
            {
                await service.ChangePasswordForSessionAsync(
                    AccountId,
                    SessionHandle,
                    CurrentPassword,
                    NewPassword,
                    cancellation.Token);
            });

        VerifyValidPassword();

        VerifyStore(
            cancellation.Token);

        Logger.VerifyNoOtherCalls();
    }

    [Test]
    public async Task ChangePasswordForSessionAsync_StoreCommitsBeforeCancellation_ShouldPreserveSuccess()
    {
        // Arrange
        using CancellationTokenSource cancellation =
            new();

        SetupValidPassword();

        Store
            .Setup(value => value.TryChangeForSessionAsync(
                AccountId,
                SessionHandle,
                CurrentPassword,
                NewPassword,
                cancellation.Token))
            .Returns(() =>
            {
                cancellation.Cancel();

                return Task.FromResult(
                    PasswordChangeOutcome.Success);
            });

        PasswordChangeService service =
            CreateService();

        // Act
        PasswordChangeResult result =
            await service.ChangePasswordForSessionAsync(
                AccountId,
                SessionHandle,
                CurrentPassword,
                NewPassword,
                cancellation.Token);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(
                cancellation.IsCancellationRequested,
                Is.True);

            Assert.That(
                result.Outcome,
                Is.EqualTo(
                    PasswordChangeOutcome.Success));

            Assert.That(
                result.IsSuccessful,
                Is.True);
        });

        VerifyValidPassword();

        VerifyStore(
            cancellation.Token);

        Logger.VerifyNoOtherCalls();
    }

    [Test]
    public async Task ChangePasswordForSessionAsync_DependencyExceptionContainsPasswords_ShouldNotExposeSecrets()
    {
        // Arrange
        SetupValidPassword();

        Store
            .Setup(value => value.TryChangeForSessionAsync(
                AccountId,
                SessionHandle,
                CurrentPassword,
                NewPassword,
                CancellationToken.None))
            .ThrowsAsync(
                new InvalidOperationException(
                    $"{AccountId}: {CurrentPassword}; {NewPassword}"));

        PasswordChangeService service =
            CreateService();

        // Act
        PasswordChangeResult result =
            await service.ChangePasswordForSessionAsync(
                AccountId,
                SessionHandle,
                CurrentPassword,
                NewPassword);

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                PasswordChangeOutcome.Failed));

        string resultText =
            result.ToString();

        Assert.Multiple(() =>
        {
            Assert.That(
                resultText,
                Does.Not.Contain(CurrentPassword));

            Assert.That(
                resultText,
                Does.Not.Contain(NewPassword));

            Assert.That(
                resultText,
                Does.Not.Contain(AccountId.ToString()));
        });

        foreach (Moq.IInvocation invocation in Logger.Invocations)
        {
            string logText =
                Convert.ToString(
                    invocation.Arguments[2])
                ?? string.Empty;

            Assert.Multiple(() =>
            {
                Assert.That(
                    logText,
                    Does.Not.Contain(CurrentPassword));

                Assert.That(
                    logText,
                    Does.Not.Contain(NewPassword));

                Assert.That(
                    logText,
                    Does.Not.Contain(AccountId.ToString()));

                Assert.That(
                    invocation.Arguments[3],
                    Is.Null);
            });
        }

        VerifyValidPassword();

        VerifyStore();

        VerifyWarning();
    }

    [Test]
    public async Task ChangePasswordForSessionAsync_ValidRequest_ShouldValidatePolicyBeforeCallingStore()
    {
        // Arrange
        MockSequence sequence =
            new();

        Policy
            .InSequence(sequence)
            .Setup(value =>
                value.Check(NewPassword))
            .Returns(Array.Empty<string>());

        Store
            .InSequence(sequence)
            .Setup(value => value.TryChangeForSessionAsync(
                AccountId,
                SessionHandle,
                CurrentPassword,
                NewPassword,
                CancellationToken.None))
            .ReturnsAsync(
                PasswordChangeOutcome.Success);

        PasswordChangeService service =
            CreateService();

        // Act
        PasswordChangeResult result =
            await service.ChangePasswordForSessionAsync(
                AccountId,
                SessionHandle,
                CurrentPassword,
                NewPassword);

        // Assert
        Assert.That(
            result.IsSuccessful,
            Is.True);

        VerifyValidPassword();

        VerifyStore();

        Logger.VerifyNoOtherCalls();
    }
}
