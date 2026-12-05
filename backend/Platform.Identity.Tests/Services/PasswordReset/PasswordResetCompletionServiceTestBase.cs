using Microsoft.Extensions.Logging;
using Moq;
using Platform.Identity.Interfaces.Credentials;
using Platform.Identity.Interfaces.PasswordReset;
using Platform.Identity.Services.PasswordReset;

namespace Platform.Identity.Tests.Services.PasswordReset;

public abstract class PasswordResetCompletionServiceTestBase
{
    protected const string ValidPassword =
        "StrongPassword123!";

    protected static readonly string ValidToken =
        new('A', 43);

    protected static readonly string ValidTokenHash =
        new('B', 64);

    protected Mock<IResetTokenGenerator> TokenGenerator
        { get; private set; } = new(MockBehavior.Strict);

    protected Mock<IPasswordPolicy> PasswordPolicy
        { get; private set; } = new(MockBehavior.Strict);

    protected Mock<IPasswordResetCompletionStore> Store
        { get; private set; } = new(MockBehavior.Strict);

    protected Mock<ILogger<PasswordResetCompletionService>> Logger
        { get; private set; } = new();

    [SetUp]
    public void SetUpCompletionDependencies()
    {
        TokenGenerator = new(MockBehavior.Strict);

        PasswordPolicy = new(MockBehavior.Strict);

        Store = new(MockBehavior.Strict);

        Logger = new();
    }

    protected PasswordResetCompletionService CreateService()
    {
        return new PasswordResetCompletionService(
            TokenGenerator.Object,
            PasswordPolicy.Object,
            Store.Object,
            Logger.Object);
    }

    protected void SetupTokenHash(
        string token,
        string tokenHash,
        bool accepted = true)
    {
        TokenGenerator
            .Setup(generator => generator.TryComputeHash(
                token,
                out tokenHash))
            .Returns(accepted);
    }

    protected void SetupValidToken()
    {
        SetupTokenHash(
            ValidToken,
            ValidTokenHash);
    }

    protected void SetupPasswordPolicy(
        string password,
        IReadOnlyList<string> errors)
    {
        PasswordPolicy
            .Setup(policy => policy.Check(password))
            .Returns(errors);
    }

    protected void SetupValidPassword()
    {
        SetupPasswordPolicy(
            ValidPassword,
            Array.Empty<string>());
    }

    protected void SetupStore(
        bool completed,
        CancellationToken cancellationToken = default)
    {
        Store
            .Setup(store => store.TryCompleteAsync(
                ValidTokenHash,
                ValidPassword,
                cancellationToken))
            .ReturnsAsync(completed);
    }

    protected void VerifyValidToken()
    {
        string tokenHash = ValidTokenHash;

        TokenGenerator.Verify(
            generator => generator.TryComputeHash(
                ValidToken,
                out tokenHash),
            Times.Once());

        TokenGenerator.VerifyNoOtherCalls();
    }

    protected void VerifyValidPassword()
    {
        PasswordPolicy.Verify(
            policy => policy.Check(ValidPassword),
            Times.Once());

        PasswordPolicy.VerifyNoOtherCalls();
    }

    protected void VerifyStore(
        CancellationToken cancellationToken = default)
    {
        Store.Verify(
            store => store.TryCompleteAsync(
                ValidTokenHash,
                ValidPassword,
                cancellationToken),
            Times.Once());

        Store.VerifyNoOtherCalls();
    }

    protected void VerifyWarning()
    {
        Logger.Verify(
            logger => logger.Log(
                LogLevel.Warning,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((state, type) =>
                    string.Equals(
                        Convert.ToString(state),
                        "Password reset completion could not be completed.",
                        StringComparison.Ordinal)),
                It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once());

        Logger.VerifyNoOtherCalls();
    }
}
