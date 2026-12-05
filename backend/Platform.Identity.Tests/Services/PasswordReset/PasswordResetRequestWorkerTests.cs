using Microsoft.Extensions.DependencyInjection;
using Moq;
using Platform.Identity.Services.PasswordReset;

namespace Platform.Identity.Tests.Services.PasswordReset;

[TestFixture]
[Category("IDN-04")]
public sealed class PasswordResetRequestWorkerTests
    : PasswordResetRequestWorkerTestBase
{
    [Test]
    public async Task ExecuteAsync_EmptyQueue_ShouldCreateNoScope()
    {
        // Arrange
        SetupRequests();

        using PasswordResetRequestWorker worker =
            CreateWorker();

        // Act
        await RunWorkerAsync(worker);

        // Assert
        ScopeFactory.VerifyNoOtherCalls();
        Reader.VerifyNoOtherCalls();
        Issuer.VerifyNoOtherCalls();
        Logger.VerifyNoOtherCalls();
    }

    [Test]
    public async Task ExecuteAsync_ActiveAccount_ShouldIssueToken()
    {
        // Arrange
        SetupRequests(Email);

        Mock<IServiceScope> scope = CreateScope();

        ScopeFactory
            .Setup(factory => factory.CreateScope())
            .Returns(scope.Object);

        SetupAccount(Email, AccountId);
        SetupIssuance(AccountId);

        using PasswordResetRequestWorker worker =
            CreateWorker();

        // Act
        await RunWorkerAsync(worker);

        // Assert
        Reader.Verify(
            reader => reader.FindActiveAccountIdAsync(
                Email,
                It.IsAny<CancellationToken>()),
            Times.Once());

        Issuer.Verify(
            issuer => issuer.IssueAsync(
                AccountId,
                It.IsAny<CancellationToken>()),
            Times.Once());

        ScopeFactory.Verify(
            factory => factory.CreateScope(),
            Times.Once());

        scope.Verify(
            serviceScope => serviceScope.Dispose(),
            Times.Once());

        Reader.VerifyNoOtherCalls();
        Issuer.VerifyNoOtherCalls();
        Logger.VerifyNoOtherCalls();
    }

    [Test]
    public async Task ExecuteAsync_AccountUnavailable_ShouldNotIssueToken()
    {
        // Arrange
        SetupRequests(Email);

        Mock<IServiceScope> scope = CreateScope();

        ScopeFactory
            .Setup(factory => factory.CreateScope())
            .Returns(scope.Object);

        SetupAccount(Email, Guid.Empty);

        using PasswordResetRequestWorker worker =
            CreateWorker();

        // Act
        await RunWorkerAsync(worker);

        // Assert
        Reader.Verify(
            reader => reader.FindActiveAccountIdAsync(
                Email,
                It.IsAny<CancellationToken>()),
            Times.Once());

        Issuer.VerifyNoOtherCalls();

        scope.Verify(
            serviceScope => serviceScope.Dispose(),
            Times.Once());

        Logger.VerifyNoOtherCalls();
    }

    [Test]
    public async Task ExecuteAsync_MultipleRequests_ShouldCreateSeparateScopes()
    {
        // Arrange
        string secondEmail = "second@example.com";

        Guid secondAccountId = Guid.NewGuid();

        SetupRequests(Email, secondEmail);

        Mock<IServiceScope> firstScope = CreateScope();
        Mock<IServiceScope> secondScope = CreateScope();

        ScopeFactory
            .SetupSequence(factory => factory.CreateScope())
            .Returns(firstScope.Object)
            .Returns(secondScope.Object);

        SetupAccount(Email, AccountId);
        SetupAccount(secondEmail, secondAccountId);

        SetupIssuance(AccountId);
        SetupIssuance(secondAccountId);

        using PasswordResetRequestWorker worker =
            CreateWorker();

        // Act
        await RunWorkerAsync(worker);

        // Assert
        ScopeFactory.Verify(
            factory => factory.CreateScope(),
            Times.Exactly(2));

        Issuer.Verify(
            issuer => issuer.IssueAsync(
                AccountId,
                It.IsAny<CancellationToken>()),
            Times.Once());

        Issuer.Verify(
            issuer => issuer.IssueAsync(
                secondAccountId,
                It.IsAny<CancellationToken>()),
            Times.Once());

        firstScope.Verify(
            scope => scope.Dispose(),
            Times.Once());

        secondScope.Verify(
            scope => scope.Dispose(),
            Times.Once());

        Issuer.VerifyNoOtherCalls();
        Logger.VerifyNoOtherCalls();
    }

    [Test]
    public async Task ExecuteAsync_LookupFailure_ShouldContinueProcessing()
    {
        // Arrange
        string secondEmail = "second@example.com";

        SetupRequests(Email, secondEmail);

        Mock<IServiceScope> firstScope = CreateScope();
        Mock<IServiceScope> secondScope = CreateScope();

        ScopeFactory
            .SetupSequence(factory => factory.CreateScope())
            .Returns(firstScope.Object)
            .Returns(secondScope.Object);

        Reader
            .Setup(reader =>
                reader.FindActiveAccountIdAsync(
                    Email,
                    It.IsAny<CancellationToken>()))
            .ThrowsAsync(
                new InvalidOperationException(
                    "Simulated lookup failure"));

        SetupAccount(secondEmail, AccountId);
        SetupIssuance(AccountId);

        using PasswordResetRequestWorker worker =
            CreateWorker();

        // Act
        await RunWorkerAsync(worker);

        // Assert
        Reader.Verify(
            reader => reader.FindActiveAccountIdAsync(
                Email,
                It.IsAny<CancellationToken>()),
            Times.Once());

        Reader.Verify(
            reader => reader.FindActiveAccountIdAsync(
                secondEmail,
                It.IsAny<CancellationToken>()),
            Times.Once());

        Issuer.Verify(
            issuer => issuer.IssueAsync(
                AccountId,
                It.IsAny<CancellationToken>()),
            Times.Once());

        Issuer.VerifyNoOtherCalls();

        firstScope.Verify(
            scope => scope.Dispose(),
            Times.Once());

        secondScope.Verify(
            scope => scope.Dispose(),
            Times.Once());

        VerifyWarning();
    }

    [Test]
    public async Task ExecuteAsync_IssuanceFailure_ShouldContinueProcessing()
    {
        // Arrange
        string secondEmail = "second@example.com";

        Guid secondAccountId = Guid.NewGuid();

        SetupRequests(Email, secondEmail);

        Mock<IServiceScope> firstScope = CreateScope();
        Mock<IServiceScope> secondScope = CreateScope();

        ScopeFactory
            .SetupSequence(factory => factory.CreateScope())
            .Returns(firstScope.Object)
            .Returns(secondScope.Object);

        SetupAccount(Email, AccountId);
        SetupAccount(secondEmail, secondAccountId);

        Issuer
            .Setup(issuer => issuer.IssueAsync(
                AccountId,
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(
                new InvalidOperationException(
                    "Simulated issuance failure"));

        SetupIssuance(secondAccountId);

        using PasswordResetRequestWorker worker =
            CreateWorker();

        // Act
        await RunWorkerAsync(worker);

        // Assert
        Issuer.Verify(
            issuer => issuer.IssueAsync(
                AccountId,
                It.IsAny<CancellationToken>()),
            Times.Once());

        Issuer.Verify(
            issuer => issuer.IssueAsync(
                secondAccountId,
                It.IsAny<CancellationToken>()),
            Times.Once());

        Issuer.VerifyNoOtherCalls();

        firstScope.Verify(
            scope => scope.Dispose(),
            Times.Once());

        secondScope.Verify(
            scope => scope.Dispose(),
            Times.Once());

        VerifyWarning();
    }

    [Test]
    public async Task ExecuteAsync_ScopeCreationFailure_ShouldContinueProcessing()
    {
        // Arrange
        string secondEmail = "second@example.com";

        SetupRequests(Email, secondEmail);

        Mock<IServiceScope> scope = CreateScope();

        ScopeFactory
            .SetupSequence(factory => factory.CreateScope())
            .Throws(
                new InvalidOperationException(
                    "Simulated scope failure"))
            .Returns(scope.Object);

        SetupAccount(secondEmail, AccountId);
        SetupIssuance(AccountId);

        using PasswordResetRequestWorker worker =
            CreateWorker();

        // Act
        await RunWorkerAsync(worker);

        // Assert
        ScopeFactory.Verify(
            factory => factory.CreateScope(),
            Times.Exactly(2));

        Reader.Verify(
            reader => reader.FindActiveAccountIdAsync(
                secondEmail,
                It.IsAny<CancellationToken>()),
            Times.Once());

        Reader.VerifyNoOtherCalls();

        Issuer.Verify(
            issuer => issuer.IssueAsync(
                AccountId,
                It.IsAny<CancellationToken>()),
            Times.Once());

        Issuer.VerifyNoOtherCalls();

        scope.Verify(
            serviceScope => serviceScope.Dispose(),
            Times.Once());

        VerifyWarning();
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task ExecuteAsync_DependencyExceptionContainsSecrets_ShouldLogWithoutSecrets(
        bool lookupFailure)
    {
        // Arrange
        string secret = "private-reset-token-value-123";

        InvalidOperationException exception =
            new($"{Email} {AccountId} {secret}");

        SetupRequests(Email);

        Mock<IServiceScope> scope = CreateScope();

        ScopeFactory
            .Setup(factory => factory.CreateScope())
            .Returns(scope.Object);

        if (lookupFailure)
        {
            Reader
                .Setup(reader =>
                    reader.FindActiveAccountIdAsync(
                        Email,
                        It.IsAny<CancellationToken>()))
                .ThrowsAsync(exception);
        }
        else
        {
            SetupAccount(Email, AccountId);

            Issuer
                .Setup(issuer => issuer.IssueAsync(
                    AccountId,
                    It.IsAny<CancellationToken>()))
                .ThrowsAsync(exception);
        }

        using PasswordResetRequestWorker worker =
            CreateWorker();

        // Act
        await RunWorkerAsync(worker);

        // Assert
        VerifyWarning();

        Assert.That(
            Logger.Invocations.Count,
            Is.EqualTo(1));

        foreach (Moq.IInvocation invocation in
            Logger.Invocations)
        {
            string message =
                Convert.ToString(invocation.Arguments[2])
                ?? string.Empty;

            Assert.Multiple(() =>
            {
                Assert.That(
                    message,
                    Does.Not.Contain(Email));

                Assert.That(
                    message,
                    Does.Not.Contain(AccountId.ToString()));

                Assert.That(
                    message,
                    Does.Not.Contain(secret));

                Assert.That(
                    invocation.Arguments[3],
                    Is.Null);
            });
        }

        Reader.Verify(
            reader => reader.FindActiveAccountIdAsync(
                Email,
                It.IsAny<CancellationToken>()),
            Times.Once());

        Issuer.Verify(
            issuer => issuer.IssueAsync(
                AccountId,
                It.IsAny<CancellationToken>()),
            lookupFailure
                ? Times.Never()
                : Times.Once());

        Issuer.VerifyNoOtherCalls();

        scope.Verify(
            serviceScope => serviceScope.Dispose(),
            Times.Once());
    }

    [Test]
    public async Task ExecuteAsync_StoppingDuringLookup_ShouldNotIssueToken()
    {
        // Arrange
        SetupRequests(Email);

        Mock<IServiceScope> scope = CreateScope();

        ScopeFactory
            .Setup(factory => factory.CreateScope())
            .Returns(scope.Object);

        TaskCompletionSource<bool> lookupStarted =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        TaskCompletionSource<Guid> pendingLookup =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        Reader
            .Setup(reader =>
                reader.FindActiveAccountIdAsync(
                    Email,
                    It.IsAny<CancellationToken>()))
            .Returns(
                (string email, CancellationToken token) =>
                {
                    lookupStarted.TrySetResult(true);

                    return pendingLookup.Task.WaitAsync(token);
                });

        using PasswordResetRequestWorker worker =
            CreateWorker();

        using CancellationTokenSource timeout =
            new(TimeSpan.FromSeconds(10));

        // Act
        await worker.StartAsync(CancellationToken.None);

        try
        {
            await lookupStarted.Task.WaitAsync(timeout.Token);
        }
        finally
        {
            await worker.StopAsync(timeout.Token);
        }

        // Assert
        Assert.That(
            worker.ExecuteTask?.IsCanceled,
            Is.True);

        Issuer.VerifyNoOtherCalls();

        scope.Verify(
            serviceScope => serviceScope.Dispose(),
            Times.Once());

        Logger.VerifyNoOtherCalls();
    }

    [Test]
    public async Task ExecuteAsync_StoppingDuringIssuance_ShouldPropagateCancellation()
    {
        // Arrange
        SetupRequests(Email);

        Mock<IServiceScope> scope = CreateScope();

        ScopeFactory
            .Setup(factory => factory.CreateScope())
            .Returns(scope.Object);

        SetupAccount(Email, AccountId);

        TaskCompletionSource<bool> issuanceStarted =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        TaskCompletionSource<bool> pendingIssuance =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        CancellationToken capturedToken = default;

        Issuer
            .Setup(issuer => issuer.IssueAsync(
                AccountId,
                It.IsAny<CancellationToken>()))
            .Returns(
                (Guid accountId, CancellationToken token) =>
                {
                    capturedToken = token;

                    issuanceStarted.TrySetResult(true);

                    return pendingIssuance.Task.WaitAsync(token);
                });

        using PasswordResetRequestWorker worker =
            CreateWorker();

        using CancellationTokenSource timeout =
            new(TimeSpan.FromSeconds(10));

        // Act
        await worker.StartAsync(CancellationToken.None);

        try
        {
            await issuanceStarted.Task.WaitAsync(timeout.Token);
        }
        finally
        {
            await worker.StopAsync(timeout.Token);
        }

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(
                capturedToken.IsCancellationRequested,
                Is.True);

            Assert.That(
                worker.ExecuteTask?.IsCanceled,
                Is.True);
        });

        Issuer.Verify(
            issuer => issuer.IssueAsync(
                AccountId,
                It.IsAny<CancellationToken>()),
            Times.Once());

        Issuer.VerifyNoOtherCalls();

        scope.Verify(
            serviceScope => serviceScope.Dispose(),
            Times.Once());

        Logger.VerifyNoOtherCalls();
    }
}
