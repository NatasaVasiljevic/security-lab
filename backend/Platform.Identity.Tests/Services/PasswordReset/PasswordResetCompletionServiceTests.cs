using Moq;
using Platform.Identity.Enums.PasswordReset;
using Platform.Identity.Models.PasswordReset;
using Platform.Identity.Services.PasswordReset;

namespace Platform.Identity.Tests.Services.PasswordReset;

[TestFixture]
[Category("IDN-04")]
public sealed class PasswordResetCompletionServiceTests
    : PasswordResetCompletionServiceTestBase
{
    [Test]
    public async Task CompleteAsync_ValidData_ShouldCompleteReset()
    {
        // Arrange
        SetupValidToken();
        SetupValidPassword();
        SetupStore(true);

        PasswordResetCompletionService service =
            CreateService();

        // Act
        PasswordResetCompletionResult result =
            await service.CompleteAsync(
                ValidToken,
                ValidPassword);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccessful, Is.True);

            Assert.That(
                result.Outcome,
                Is.EqualTo(
                    PasswordResetCompletionOutcome.Completed));

            Assert.That(result.PasswordErrors, Is.Empty);
        });

        VerifyValidToken();
        VerifyValidPassword();
        VerifyStore();

        Logger.VerifyNoOtherCalls();
    }

    [TestCase("")]
    [TestCase(" ")]
    [TestCase("   ")]
    [TestCase("\t")]
    [TestCase("\r\n")]
    public async Task CompleteAsync_EmptyToken_ShouldRejectWithoutDependencyCalls(
        string token)
    {
        // Arrange
        PasswordResetCompletionService service =
            CreateService();

        // Act
        PasswordResetCompletionResult result =
            await service.CompleteAsync(
                token,
                ValidPassword);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccessful, Is.False);

            Assert.That(
                result.Outcome,
                Is.EqualTo(
                    PasswordResetCompletionOutcome.Rejected));

            Assert.That(result.PasswordErrors, Is.Empty);
        });

        TokenGenerator.VerifyNoOtherCalls();
        PasswordPolicy.VerifyNoOtherCalls();
        Store.VerifyNoOtherCalls();
        Logger.VerifyNoOtherCalls();
    }

    [TestCase("invalid-token")]
    [TestCase("token-with-invalid-characters!")]
    [TestCase("short")]
    public async Task CompleteAsync_TokenHasherRejects_ShouldNotCallPolicyOrStore(
        string token)
    {
        // Arrange
        string tokenHash = string.Empty;

        SetupTokenHash(
            token,
            tokenHash,
            false);

        PasswordResetCompletionService service =
            CreateService();

        // Act
        PasswordResetCompletionResult result =
            await service.CompleteAsync(
                token,
                ValidPassword);

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                PasswordResetCompletionOutcome.Rejected));

        TokenGenerator.Verify(
            generator => generator.TryComputeHash(
                token,
                out tokenHash),
            Times.Once());

        TokenGenerator.VerifyNoOtherCalls();
        PasswordPolicy.VerifyNoOtherCalls();
        Store.VerifyNoOtherCalls();
        Logger.VerifyNoOtherCalls();
    }

    [TestCase(0)]
    [TestCase(1)]
    [TestCase(63)]
    [TestCase(65)]
    [TestCase(128)]
    public async Task CompleteAsync_InvalidHashLength_ShouldRejectWithoutStoreCall(
        int length)
    {
        // Arrange
        string tokenHash = new('A', length);

        SetupTokenHash(
            ValidToken,
            tokenHash);

        PasswordResetCompletionService service =
            CreateService();

        // Act
        PasswordResetCompletionResult result =
            await service.CompleteAsync(
                ValidToken,
                ValidPassword);

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                PasswordResetCompletionOutcome.Rejected));

        TokenGenerator.Verify(
            generator => generator.TryComputeHash(
                ValidToken,
                out tokenHash),
            Times.Once());

        TokenGenerator.VerifyNoOtherCalls();
        PasswordPolicy.VerifyNoOtherCalls();
        Store.VerifyNoOtherCalls();
        Logger.VerifyNoOtherCalls();
    }

    [TestCase('a')]
    [TestCase('f')]
    [TestCase('G')]
    [TestCase(' ')]
    [TestCase('\n')]
    [TestCase('\0')]
    [TestCase('!')]
    public async Task CompleteAsync_InvalidHashCharacter_ShouldRejectWithoutStoreCall(
        char character)
    {
        // Arrange
        string tokenHash =
            new string('A', 63) + character;

        SetupTokenHash(
            ValidToken,
            tokenHash);

        PasswordResetCompletionService service =
            CreateService();

        // Act
        PasswordResetCompletionResult result =
            await service.CompleteAsync(
                ValidToken,
                ValidPassword);

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                PasswordResetCompletionOutcome.Rejected));

        TokenGenerator.Verify(
            generator => generator.TryComputeHash(
                ValidToken,
                out tokenHash),
            Times.Once());

        TokenGenerator.VerifyNoOtherCalls();
        PasswordPolicy.VerifyNoOtherCalls();
        Store.VerifyNoOtherCalls();
        Logger.VerifyNoOtherCalls();
    }

    [TestCase('0')]
    [TestCase('9')]
    [TestCase('A')]
    [TestCase('F')]
    public async Task CompleteAsync_ValidHashCharacters_ShouldForwardHashToStore(
        char character)
    {
        // Arrange
        string tokenHash = new(character, 64);

        SetupTokenHash(
            ValidToken,
            tokenHash);

        SetupValidPassword();

        Store
            .Setup(store => store.TryCompleteAsync(
                tokenHash,
                ValidPassword,
                CancellationToken.None))
            .ReturnsAsync(true);

        PasswordResetCompletionService service =
            CreateService();

        // Act
        PasswordResetCompletionResult result =
            await service.CompleteAsync(
                ValidToken,
                ValidPassword);

        // Assert
        Assert.That(result.IsSuccessful, Is.True);

        TokenGenerator.Verify(
            generator => generator.TryComputeHash(
                ValidToken,
                out tokenHash),
            Times.Once());

        Store.Verify(
            store => store.TryCompleteAsync(
                tokenHash,
                ValidPassword,
                CancellationToken.None),
            Times.Once());

        VerifyValidPassword();

        TokenGenerator.VerifyNoOtherCalls();
        Store.VerifyNoOtherCalls();
        Logger.VerifyNoOtherCalls();
    }

    [TestCase("")]
    [TestCase("weak")]
    [TestCase("123456789012")]
    [TestCase("passwordpassword")]
    public async Task CompleteAsync_PasswordPolicyRejects_ShouldReturnErrorsWithoutStoreCall(
        string password)
    {
        // Arrange
        SetupValidToken();

        string[] errors =
        [
            "Password policy violation."
        ];

        SetupPasswordPolicy(
            password,
            errors);

        PasswordResetCompletionService service =
            CreateService();

        // Act
        PasswordResetCompletionResult result =
            await service.CompleteAsync(
                ValidToken,
                password);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccessful, Is.False);

            Assert.That(
                result.Outcome,
                Is.EqualTo(
                    PasswordResetCompletionOutcome.InvalidPassword));

            Assert.That(
                result.PasswordErrors,
                Is.EqualTo(errors));
        });

        VerifyValidToken();

        PasswordPolicy.Verify(
            policy => policy.Check(password),
            Times.Once());

        PasswordPolicy.VerifyNoOtherCalls();
        Store.VerifyNoOtherCalls();
        Logger.VerifyNoOtherCalls();
    }

    [Test]
    public async Task CompleteAsync_MultiplePasswordViolations_ShouldReturnAllErrors()
    {
        // Arrange
        SetupValidToken();

        string password = "weak";

        string[] errors =
        [
            "Password is too short.",
            "Password must contain an uppercase letter.",
            "Password must contain a digit.",
            "Password must contain a special character."
        ];

        SetupPasswordPolicy(
            password,
            errors);

        PasswordResetCompletionService service =
            CreateService();

        // Act
        PasswordResetCompletionResult result =
            await service.CompleteAsync(
                ValidToken,
                password);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(
                result.Outcome,
                Is.EqualTo(
                    PasswordResetCompletionOutcome.InvalidPassword));

            Assert.That(
                result.PasswordErrors,
                Is.EqualTo(errors));
        });

        VerifyValidToken();

        PasswordPolicy.Verify(
            policy => policy.Check(password),
            Times.Once());

        PasswordPolicy.VerifyNoOtherCalls();
        Store.VerifyNoOtherCalls();
        Logger.VerifyNoOtherCalls();
    }

    [Test]
    public async Task CompleteAsync_StoreRejects_ShouldReturnGenericRejection()
    {
        // Arrange
        SetupValidToken();
        SetupValidPassword();
        SetupStore(false);

        PasswordResetCompletionService service =
            CreateService();

        // Act
        PasswordResetCompletionResult result =
            await service.CompleteAsync(
                ValidToken,
                ValidPassword);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccessful, Is.False);

            Assert.That(
                result.Outcome,
                Is.EqualTo(
                    PasswordResetCompletionOutcome.Rejected));

            Assert.That(
                result.Message,
                Is.EqualTo(
                    PasswordResetCompletionResult.Rejected()
                        .Message));

            Assert.That(result.PasswordErrors, Is.Empty);
        });

        VerifyValidToken();
        VerifyValidPassword();
        VerifyStore();

        Logger.VerifyNoOtherCalls();
    }

    [Test]
    public async Task CompleteAsync_StoreFailure_ShouldReturnUnavailable()
    {
        // Arrange
        SetupValidToken();
        SetupValidPassword();

        Store
            .Setup(store => store.TryCompleteAsync(
                ValidTokenHash,
                ValidPassword,
                CancellationToken.None))
            .ThrowsAsync(
                new InvalidOperationException(
                    "Simulated database failure."));

        PasswordResetCompletionService service =
            CreateService();

        // Act
        PasswordResetCompletionResult result =
            await service.CompleteAsync(
                ValidToken,
                ValidPassword);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccessful, Is.False);

            Assert.That(
                result.Outcome,
                Is.EqualTo(
                    PasswordResetCompletionOutcome.Unavailable));

            Assert.That(result.PasswordErrors, Is.Empty);
        });

        VerifyValidToken();
        VerifyValidPassword();
        VerifyStore();
        VerifyWarning();
    }

    [Test]
    public async Task CompleteAsync_TokenHasherFailure_ShouldReturnUnavailable()
    {
        // Arrange
        string tokenHash = string.Empty;

        TokenGenerator
            .Setup(generator => generator.TryComputeHash(
                ValidToken,
                out tokenHash))
            .Throws(
                new InvalidOperationException(
                    "Simulated token hashing failure."));

        PasswordResetCompletionService service =
            CreateService();

        // Act
        PasswordResetCompletionResult result =
            await service.CompleteAsync(
                ValidToken,
                ValidPassword);

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                PasswordResetCompletionOutcome.Unavailable));

        TokenGenerator.Verify(
            generator => generator.TryComputeHash(
                ValidToken,
                out tokenHash),
            Times.Once());

        TokenGenerator.VerifyNoOtherCalls();
        PasswordPolicy.VerifyNoOtherCalls();
        Store.VerifyNoOtherCalls();

        VerifyWarning();
    }

    [Test]
    public async Task CompleteAsync_PasswordPolicyFailure_ShouldReturnUnavailable()
    {
        // Arrange
        SetupValidToken();

        PasswordPolicy
            .Setup(policy => policy.Check(ValidPassword))
            .Throws(
                new InvalidOperationException(
                    "Simulated password policy failure."));

        PasswordResetCompletionService service =
            CreateService();

        // Act
        PasswordResetCompletionResult result =
            await service.CompleteAsync(
                ValidToken,
                ValidPassword);

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                PasswordResetCompletionOutcome.Unavailable));

        VerifyValidToken();
        VerifyValidPassword();

        Store.VerifyNoOtherCalls();

        VerifyWarning();
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task CompleteAsync_PreCancelledRequest_ShouldNotCallDependencies(
        bool validInput)
    {
        // Arrange
        using CancellationTokenSource cancellation = new();

        cancellation.Cancel();

        string token = validInput
            ? ValidToken
            : string.Empty;

        PasswordResetCompletionService service =
            CreateService();

        // Act & Assert
        await Assert.ThrowsAsync(
            Is.InstanceOf<OperationCanceledException>(),
            async () =>
            {
                await service.CompleteAsync(
                    token,
                    ValidPassword,
                    cancellation.Token);
            });

        TokenGenerator.VerifyNoOtherCalls();
        PasswordPolicy.VerifyNoOtherCalls();
        Store.VerifyNoOtherCalls();
        Logger.VerifyNoOtherCalls();
    }

    [Test]
    public async Task CompleteAsync_ValidCancellationToken_ShouldForwardTokenToStore()
    {
        // Arrange
        using CancellationTokenSource cancellation = new();

        SetupValidToken();
        SetupValidPassword();

        SetupStore(
            true,
            cancellation.Token);

        PasswordResetCompletionService service =
            CreateService();

        // Act
        PasswordResetCompletionResult result =
            await service.CompleteAsync(
                ValidToken,
                ValidPassword,
                cancellation.Token);

        // Assert
        Assert.That(result.IsSuccessful, Is.True);

        VerifyValidToken();
        VerifyValidPassword();
        VerifyStore(cancellation.Token);

        Logger.VerifyNoOtherCalls();
    }

    [Test]
    public async Task CompleteAsync_CancelledDuringPasswordValidation_ShouldNotCallStore()
    {
        // Arrange
        using CancellationTokenSource cancellation = new();

        SetupValidToken();

        PasswordPolicy
            .Setup(policy => policy.Check(ValidPassword))
            .Returns(() =>
            {
                cancellation.Cancel();

                return Array.Empty<string>();
            });

        PasswordResetCompletionService service =
            CreateService();

        // Act & Assert
        await Assert.ThrowsAsync(
            Is.InstanceOf<OperationCanceledException>(),
            async () =>
            {
                await service.CompleteAsync(
                    ValidToken,
                    ValidPassword,
                    cancellation.Token);
            });

        VerifyValidToken();
        VerifyValidPassword();

        Store.VerifyNoOtherCalls();
        Logger.VerifyNoOtherCalls();
    }

    [Test]
    public async Task CompleteAsync_CancelledDuringStoreOperation_ShouldPropagateCancellation()
    {
        // Arrange
        using CancellationTokenSource cancellation = new();

        SetupValidToken();
        SetupValidPassword();

        Store
            .Setup(store => store.TryCompleteAsync(
                ValidTokenHash,
                ValidPassword,
                cancellation.Token))
            .Returns(() =>
            {
                cancellation.Cancel();

                return Task.FromCanceled<bool>(
                    cancellation.Token);
            });

        PasswordResetCompletionService service =
            CreateService();

        // Act & Assert
        await Assert.ThrowsAsync(
            Is.InstanceOf<OperationCanceledException>(),
            async () =>
            {
                await service.CompleteAsync(
                    ValidToken,
                    ValidPassword,
                    cancellation.Token);
            });

        VerifyValidToken();
        VerifyValidPassword();
        VerifyStore(cancellation.Token);

        Logger.VerifyNoOtherCalls();
    }

    [Test]
    public async Task CompleteAsync_StoreFailsAfterCancellation_ShouldPropagateCancellation()
    {
        // Arrange
        using CancellationTokenSource cancellation = new();

        SetupValidToken();
        SetupValidPassword();

        Store
            .Setup(store => store.TryCompleteAsync(
                ValidTokenHash,
                ValidPassword,
                cancellation.Token))
            .Returns(() =>
            {
                cancellation.Cancel();

                return Task.FromException<bool>(
                    new InvalidOperationException(
                        "Simulated interrupted database operation."));
            });

        PasswordResetCompletionService service =
            CreateService();

        // Act & Assert
        await Assert.ThrowsAsync(
            Is.InstanceOf<OperationCanceledException>(),
            async () =>
            {
                await service.CompleteAsync(
                    ValidToken,
                    ValidPassword,
                    cancellation.Token);
            });

        VerifyValidToken();
        VerifyValidPassword();
        VerifyStore(cancellation.Token);

        Logger.VerifyNoOtherCalls();
    }

    [Test]
    public async Task CompleteAsync_StoreCommittedBeforeCancellation_ShouldPreserveSuccess()
    {
        // Arrange
        using CancellationTokenSource cancellation = new();

        SetupValidToken();
        SetupValidPassword();

        Store
            .Setup(store => store.TryCompleteAsync(
                ValidTokenHash,
                ValidPassword,
                cancellation.Token))
            .Returns(() =>
            {
                cancellation.Cancel();

                return Task.FromResult(true);
            });

        PasswordResetCompletionService service =
            CreateService();

        // Act
        PasswordResetCompletionResult result =
            await service.CompleteAsync(
                ValidToken,
                ValidPassword,
                cancellation.Token);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(
                cancellation.IsCancellationRequested,
                Is.True);

            Assert.That(result.IsSuccessful, Is.True);

            Assert.That(
                result.Outcome,
                Is.EqualTo(
                    PasswordResetCompletionOutcome.Completed));
        });

        VerifyValidToken();
        VerifyValidPassword();
        VerifyStore(cancellation.Token);

        Logger.VerifyNoOtherCalls();
    }

    [Test]
    public async Task CompleteAsync_StoreExceptionContainsSecrets_ShouldNotExposeSecrets()
    {
        // Arrange
        SetupValidToken();
        SetupValidPassword();

        string secret =
            $"{ValidToken} {ValidTokenHash} {ValidPassword}";

        Store
            .Setup(store => store.TryCompleteAsync(
                ValidTokenHash,
                ValidPassword,
                CancellationToken.None))
            .ThrowsAsync(
                new InvalidOperationException(secret));

        PasswordResetCompletionService service =
            CreateService();

        // Act
        PasswordResetCompletionResult result =
            await service.CompleteAsync(
                ValidToken,
                ValidPassword);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(
                result.Outcome,
                Is.EqualTo(
                    PasswordResetCompletionOutcome.Unavailable));

            Assert.That(
                result.Message,
                Does.Not.Contain(ValidToken));

            Assert.That(
                result.Message,
                Does.Not.Contain(ValidTokenHash));

            Assert.That(
                result.Message,
                Does.Not.Contain(ValidPassword));

            Assert.That(result.PasswordErrors, Is.Empty);
        });

        VerifyWarning();

        Assert.That(
            Logger.Invocations.Count,
            Is.EqualTo(1));

        foreach (Moq.IInvocation invocation in Logger.Invocations)
        {
            string message =
                Convert.ToString(invocation.Arguments[2])
                ?? string.Empty;

            Assert.Multiple(() =>
            {
                Assert.That(
                    message,
                    Does.Not.Contain(ValidToken));

                Assert.That(
                    message,
                    Does.Not.Contain(ValidTokenHash));

                Assert.That(
                    message,
                    Does.Not.Contain(ValidPassword));

                Assert.That(
                    invocation.Arguments[3],
                    Is.Null);
            });
        }

        VerifyValidToken();
        VerifyValidPassword();
        VerifyStore();
    }

    [Test]
    public async Task CompleteAsync_ValidData_ShouldExecuteDependenciesInCorrectOrder()
    {
        // Arrange
        MockSequence sequence = new();

        string tokenHash = ValidTokenHash;

        TokenGenerator
            .InSequence(sequence)
            .Setup(generator => generator.TryComputeHash(
                ValidToken,
                out tokenHash))
            .Returns(true);

        PasswordPolicy
            .InSequence(sequence)
            .Setup(policy => policy.Check(ValidPassword))
            .Returns(Array.Empty<string>());

        Store
            .InSequence(sequence)
            .Setup(store => store.TryCompleteAsync(
                ValidTokenHash,
                ValidPassword,
                CancellationToken.None))
            .ReturnsAsync(true);

        PasswordResetCompletionService service =
            CreateService();

        // Act
        PasswordResetCompletionResult result =
            await service.CompleteAsync(
                ValidToken,
                ValidPassword);

        // Assert
        Assert.That(result.IsSuccessful, Is.True);

        VerifyValidToken();
        VerifyValidPassword();
        VerifyStore();

        Logger.VerifyNoOtherCalls();
    }
}
