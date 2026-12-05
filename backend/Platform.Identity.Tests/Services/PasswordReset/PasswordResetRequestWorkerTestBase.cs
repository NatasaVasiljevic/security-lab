using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using Platform.Identity.Interfaces.PasswordReset;
using Platform.Identity.Services.PasswordReset;

namespace Platform.Identity.Tests.Services.PasswordReset;

public abstract class PasswordResetRequestWorkerTestBase
{
    protected const string Email = "student@example.com";

    protected static readonly Guid AccountId =
        Guid.Parse("11111111-1111-4111-8111-111111111111");

    protected Mock<IPasswordResetRequestQueue> Queue
        { get; private set; } = new(MockBehavior.Strict);

    protected Mock<IPasswordResetAccountReader> Reader
        { get; private set; } = new(MockBehavior.Strict);

    protected Mock<IPasswordResetTokenIssuer> Issuer
        { get; private set; } = new(MockBehavior.Strict);

    protected Mock<IServiceScopeFactory> ScopeFactory
        { get; private set; } = new(MockBehavior.Strict);

    protected Mock<ILogger<PasswordResetRequestWorker>> Logger
        { get; private set; } = new();

    [SetUp]
    public void SetUpWorkerDependencies()
    {
        Queue = new(MockBehavior.Strict);
        Reader = new(MockBehavior.Strict);
        Issuer = new(MockBehavior.Strict);
        ScopeFactory = new(MockBehavior.Strict);
        Logger = new();
    }

    protected PasswordResetRequestWorker CreateWorker()
    {
        return new PasswordResetRequestWorker(
            Queue.Object,
            ScopeFactory.Object,
            Logger.Object);
    }

    protected Mock<IServiceScope> CreateScope()
    {
        Mock<IServiceProvider> provider =
            new(MockBehavior.Strict);

        provider
            .Setup(serviceProvider =>
                serviceProvider.GetService(
                    typeof(IPasswordResetAccountReader)))
            .Returns(Reader.Object);

        provider
            .Setup(serviceProvider =>
                serviceProvider.GetService(
                    typeof(IPasswordResetTokenIssuer)))
            .Returns(Issuer.Object);

        Mock<IServiceScope> scope =
            new(MockBehavior.Strict);

        scope
            .SetupGet(serviceScope =>
                serviceScope.ServiceProvider)
            .Returns(provider.Object);

        scope
            .Setup(serviceScope => serviceScope.Dispose());

        return scope;
    }

    protected void SetupRequests(params string[] emails)
    {
        Queue
            .Setup(queue => queue.ReadAllAsync(
                It.IsAny<CancellationToken>()))
            .Returns((CancellationToken token) =>
                EnumerateRequestsAsync(emails, token));
    }

    protected void SetupAccount(
        string email,
        Guid accountId)
    {
        Reader
            .Setup(reader =>
                reader.FindActiveAccountIdAsync(
                    email,
                    It.IsAny<CancellationToken>()))
            .ReturnsAsync(accountId);
    }

    protected void SetupIssuance(Guid accountId)
    {
        Issuer
            .Setup(issuer => issuer.IssueAsync(
                accountId,
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
    }

    protected static async Task RunWorkerAsync(
        PasswordResetRequestWorker worker)
    {
        await worker.StartAsync(CancellationToken.None);

        try
        {
            Assert.That(
                worker.ExecuteTask,
                Is.InstanceOf<Task>());

            if (worker.ExecuteTask is Task execution)
            {
                await execution.WaitAsync(
                    TimeSpan.FromSeconds(10));
            }
        }
        finally
        {
            using CancellationTokenSource timeout =
                new(TimeSpan.FromSeconds(10));

            await worker.StopAsync(timeout.Token);
        }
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
                        "Password reset background processing failed.",
                        StringComparison.Ordinal)),
                It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once());
    }

    private static async IAsyncEnumerable<string>
        EnumerateRequestsAsync(
            IEnumerable<string> emails,
            [System.Runtime.CompilerServices.EnumeratorCancellation]
            CancellationToken cancellationToken = default)
    {
        await Task.CompletedTask;

        foreach (string email in emails)
        {
            cancellationToken.ThrowIfCancellationRequested();

            yield return email;
        }
    }
}
