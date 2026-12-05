using Microsoft.Extensions.Logging;
using Moq;
using Platform.Identity.Interfaces.Credentials;
using Platform.Identity.Models.Credentials;
using Platform.Identity.Services.Credentials;

namespace Platform.Identity.Tests.Services.Credentials;

public abstract class PasswordChangeServiceTestBase
{
    protected static readonly Guid AccountId =
        Guid.Parse("61b74b73-ae79-487a-b9cc-1b0ecf21fb04");

    protected static readonly Guid SessionHandle = Guid.NewGuid();

    protected const string CurrentPassword =
        "CurrentPassword123!";

    protected const string NewPassword =
        "NewPassword456!";

    protected Mock<IPasswordChangeStore> Store { get; private set; } =
        new(MockBehavior.Strict);

    protected Mock<IPasswordPolicy> Policy { get; private set; } =
        new(MockBehavior.Strict);

    protected Mock<ILogger<PasswordChangeService>> Logger
    {
        get;
        private set;
    } = new();

    [SetUp]
    public void SetUp()
    {
        Store = new Mock<IPasswordChangeStore>(
            MockBehavior.Strict);

        Policy = new Mock<IPasswordPolicy>(
            MockBehavior.Strict);

        Logger =
            new Mock<ILogger<PasswordChangeService>>();
    }

    protected PasswordChangeService CreateService()
    {
        return new PasswordChangeService(
            Store.Object,
            Policy.Object,
            Logger.Object);
    }

    protected void SetupValidPassword()
    {
        Policy
            .Setup(value =>
                value.Check(NewPassword))
            .Returns(Array.Empty<string>());
    }

    protected void SetupStore(
        PasswordChangeOutcome outcome,
        CancellationToken cancellationToken = default)
    {
        Store
            .Setup(value => value.TryChangeForSessionAsync(
                AccountId,
                SessionHandle,
                CurrentPassword,
                NewPassword,
                cancellationToken))
            .ReturnsAsync(outcome);
    }

    protected void VerifyValidPassword()
    {
        Policy.Verify(
            value => value.Check(NewPassword),
            Times.Once());

        Policy.VerifyNoOtherCalls();
    }

    protected void VerifyStore(
        CancellationToken cancellationToken = default)
    {
        Store.Verify(
            value => value.TryChangeForSessionAsync(
                AccountId,
                SessionHandle,
                CurrentPassword,
                NewPassword,
                cancellationToken),
            Times.Once());

        Store.VerifyNoOtherCalls();
    }

    protected void VerifyWarning()
    {
        Logger.Verify(
            value => value.Log(
                LogLevel.Warning,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((state, type) =>
                    string.Equals(
                        Convert.ToString(state),
                        "Password change could not be completed.",
                        StringComparison.Ordinal)),
                It.IsAny<Exception?>(),
                It.IsAny<Func<
                    It.IsAnyType,
                    Exception?,
                    string>>()),
            Times.Once());

        Logger.VerifyNoOtherCalls();
    }
}
