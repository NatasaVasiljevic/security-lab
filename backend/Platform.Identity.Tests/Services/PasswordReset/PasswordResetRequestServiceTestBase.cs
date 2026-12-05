using Microsoft.Extensions.Logging;
using Moq;
using Platform.Identity.Interfaces.PasswordReset;
using Platform.Identity.Services.PasswordReset;

namespace Platform.Identity.Tests.Services.PasswordReset;

public abstract class PasswordResetRequestServiceTestBase
{
    protected const string Email = "student@example.com";

    protected Mock<IPasswordResetRequestQueue> Queue
        { get; private set; } = new(MockBehavior.Strict);

    protected Mock<ILogger<PasswordResetRequestService>> Logger
        { get; private set; } = new();

    [SetUp]
    public void SetUpRequestDependencies()
    {
        Queue = new(MockBehavior.Strict);
        Logger = new();
    }

    protected PasswordResetRequestService CreateService()
    {
        return new PasswordResetRequestService(
            Queue.Object,
            Logger.Object);
    }

    protected void SetupEnqueue(
        bool accepted,
        string email = Email)
    {
        Queue
            .Setup(queue => queue.TryEnqueue(email))
            .Returns(accepted);
    }

    protected void VerifyEnqueue(string email = Email)
    {
        Queue.Verify(
            queue => queue.TryEnqueue(email),
            Times.Once());

        Queue.VerifyNoOtherCalls();
    }

    protected void VerifyWarning(string message)
    {
        Logger.Verify(
            logger => logger.Log(
                LogLevel.Warning,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((state, type) =>
                    string.Equals(
                        Convert.ToString(state),
                        message,
                        StringComparison.Ordinal)),
                It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once());
    }
}
