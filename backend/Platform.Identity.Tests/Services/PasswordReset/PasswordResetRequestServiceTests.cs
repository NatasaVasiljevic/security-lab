using Moq;
using Platform.Identity.Models.PasswordReset;
using Platform.Identity.Services.PasswordReset;

namespace Platform.Identity.Tests.Services.PasswordReset;

[TestFixture]
[Category("IDN-04")]
public sealed class PasswordResetRequestServiceTests
    : PasswordResetRequestServiceTestBase
{
    [TestCase("student@example.com")]
    [TestCase("STUDENT@EXAMPLE.COM")]
    [TestCase("  student@example.com  ")]
    [TestCase("  STUDENT@EXAMPLE.COM  ")]
    public async Task RequestAsync_ValidEmail_ShouldEnqueueNormalizedEmail(
        string email)
    {
        // Arrange
        SetupEnqueue(true);

        PasswordResetRequestService service = CreateService();

        // Act
        PasswordResetRequestResult result =
            await service.RequestAsync(email);

        // Assert
        Assert.That(
            result,
            Is.EqualTo(
                PasswordResetRequestResult.Accepted()));

        VerifyEnqueue();
        Logger.VerifyNoOtherCalls();
    }

    [TestCase("")]
    [TestCase(" ")]
    [TestCase("invalid")]
    [TestCase("example@")]
    [TestCase("@example.com")]
    [TestCase("spaces in@example.com")]
    [TestCase("Student <student@example.com>")]
    [TestCase("student@example.com,other@example.com")]
    [TestCase("student@example.com;other@example.com")]
    [TestCase("student@example.com\r\n")]
    [TestCase("student@example.com\n")]
    [TestCase("student\t@example.com")]
    [TestCase("\tstudent@example.com")]
    [TestCase("student\0@example.com")]
    public async Task RequestAsync_InvalidEmail_ShouldRejectWithoutEnqueue(
        string email)
    {
        // Arrange
        PasswordResetRequestService service = CreateService();

        // Act
        PasswordResetRequestResult result =
            await service.RequestAsync(email);

        // Assert
        Assert.That(
            result,
            Is.EqualTo(
                PasswordResetRequestResult.InvalidEmail()));

        Queue.VerifyNoOtherCalls();
        Logger.VerifyNoOtherCalls();
    }

    [TestCase(255)]
    [TestCase(256)]
    [TestCase(320)]
    [TestCase(1024)]
    public async Task RequestAsync_ExcessivelyLongEmail_ShouldRejectWithoutEnqueue(
        int length)
    {
        // Arrange
        string domain = "@example.com";

        string email =
            new string('a', length - domain.Length) +
            domain;

        PasswordResetRequestService service = CreateService();

        // Act
        PasswordResetRequestResult result =
            await service.RequestAsync(email);

        // Assert
        Assert.That(
            result,
            Is.EqualTo(
                PasswordResetRequestResult.InvalidEmail()));

        Queue.VerifyNoOtherCalls();
        Logger.VerifyNoOtherCalls();
    }

    [Test]
    public async Task RequestAsync_QueueFull_ShouldReturnGenericResponse()
    {
        // Arrange
        SetupEnqueue(false);

        PasswordResetRequestService service = CreateService();

        // Act
        PasswordResetRequestResult result =
            await service.RequestAsync(Email);

        // Assert
        Assert.That(
            result,
            Is.EqualTo(
                PasswordResetRequestResult.Accepted()));

        VerifyEnqueue();

        VerifyWarning(
            "Password reset request could not be queued.");
    }

    [Test]
    public async Task RequestAsync_QueueFailure_ShouldReturnGenericResponse()
    {
        // Arrange
        Queue
            .Setup(queue => queue.TryEnqueue(Email))
            .Throws(
                new InvalidOperationException(
                    "Internal queue failure"));

        PasswordResetRequestService service = CreateService();

        // Act
        PasswordResetRequestResult result =
            await service.RequestAsync(Email);

        // Assert
        Assert.That(
            result,
            Is.EqualTo(
                PasswordResetRequestResult.Accepted()));

        VerifyEnqueue();

        VerifyWarning(
            "Password reset request could not be processed.");
    }

    [Test]
    public async Task RequestAsync_DifferentEmails_ShouldReturnIdenticalResponses()
    {
        // Arrange
        string firstEmail = "existing@example.com";
        string secondEmail = "missing@example.com";

        SetupEnqueue(true, firstEmail);
        SetupEnqueue(true, secondEmail);

        PasswordResetRequestService service = CreateService();

        // Act
        PasswordResetRequestResult first =
            await service.RequestAsync(firstEmail);

        PasswordResetRequestResult second =
            await service.RequestAsync(secondEmail);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(first, Is.EqualTo(second));

            Assert.That(
                first,
                Is.EqualTo(
                    PasswordResetRequestResult.Accepted()));

            Assert.That(
                first.Message,
                Does.Not.Contain(firstEmail));

            Assert.That(
                second.Message,
                Does.Not.Contain(secondEmail));
        });

        Queue.Verify(
            queue => queue.TryEnqueue(firstEmail),
            Times.Once());

        Queue.Verify(
            queue => queue.TryEnqueue(secondEmail),
            Times.Once());

        Queue.VerifyNoOtherCalls();
        Logger.VerifyNoOtherCalls();
    }

    [Test]
    public async Task RequestAsync_DifferentQueueOutcomes_ShouldReturnIdenticalResponses()
    {
        // Arrange
        Queue
            .SetupSequence(queue => queue.TryEnqueue(Email))
            .Returns(true)
            .Returns(false)
            .Throws(
                new InvalidOperationException(
                    "Internal failure"));

        PasswordResetRequestService service = CreateService();

        // Act
        PasswordResetRequestResult queued =
            await service.RequestAsync(Email);

        PasswordResetRequestResult rejected =
            await service.RequestAsync(Email);

        PasswordResetRequestResult failed =
            await service.RequestAsync(Email);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(queued, Is.EqualTo(rejected));
            Assert.That(queued, Is.EqualTo(failed));

            Assert.That(
                queued,
                Is.EqualTo(
                    PasswordResetRequestResult.Accepted()));
        });

        Queue.Verify(
            queue => queue.TryEnqueue(Email),
            Times.Exactly(3));

        Queue.VerifyNoOtherCalls();

        VerifyWarning(
            "Password reset request could not be queued.");

        VerifyWarning(
            "Password reset request could not be processed.");
    }

    [TestCase("student@example.com")]
    [TestCase("")]
    public async Task RequestAsync_PreCancelledRequest_ShouldNotEnqueue(
        string email)
    {
        // Arrange
        using CancellationTokenSource cancellation = new();

        cancellation.Cancel();

        PasswordResetRequestService service = CreateService();

        // Act
        Task<PasswordResetRequestResult> request =
            service.RequestAsync(
                email,
                cancellation.Token);

        // Assert
        Assert.That(request.IsCanceled, Is.True);

        await Assert.ThrowsAsync<TaskCanceledException>(
            async () =>
            {
                await request;
            });

        Queue.VerifyNoOtherCalls();
        Logger.VerifyNoOtherCalls();
    }

    [Test]
    public async Task RequestAsync_QueueFailsAfterCancellation_ShouldPropagateCancellation()
    {
        // Arrange
        using CancellationTokenSource cancellation = new();

        Queue
            .Setup(queue => queue.TryEnqueue(Email))
            .Returns(() =>
            {
                cancellation.Cancel();

                throw new InvalidOperationException(
                    "Simulated queue failure");
            });

        PasswordResetRequestService service = CreateService();

        // Act & Assert
        await Assert.ThrowsAsync<OperationCanceledException>(
            async () =>
            {
                await service.RequestAsync(
                    Email,
                    cancellation.Token);
            });

        VerifyEnqueue();
        Logger.VerifyNoOtherCalls();
    }

    [Test]
    public async Task RequestAsync_AcceptedBeforeCancellation_ShouldPreserveAcceptance()
    {
        // Arrange
        using CancellationTokenSource cancellation = new();

        Queue
            .Setup(queue => queue.TryEnqueue(Email))
            .Returns(() =>
            {
                cancellation.Cancel();

                return true;
            });

        PasswordResetRequestService service = CreateService();

        // Act
        PasswordResetRequestResult result =
            await service.RequestAsync(
                Email,
                cancellation.Token);

        // Assert
        Assert.That(
            result,
            Is.EqualTo(
                PasswordResetRequestResult.Accepted()));

        VerifyEnqueue();
        Logger.VerifyNoOtherCalls();
    }

    [Test]
    public async Task RequestAsync_QueueExceptionContainsSecrets_ShouldNotExposeSecrets()
    {
        // Arrange
        string secret = "private-reset-token-value-123";

        Queue
            .Setup(queue => queue.TryEnqueue(Email))
            .Throws(
                new InvalidOperationException(
                    $"{Email} {secret}"));

        PasswordResetRequestService service = CreateService();

        // Act
        PasswordResetRequestResult result =
            await service.RequestAsync(Email);

        // Assert
        Assert.That(
            result,
            Is.EqualTo(
                PasswordResetRequestResult.Accepted()));

        VerifyEnqueue();

        VerifyWarning(
            "Password reset request could not be processed.");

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
                    Does.Not.Contain(secret));

                Assert.That(
                    invocation.Arguments[3],
                    Is.Null);

                Assert.That(
                    result.Message,
                    Does.Not.Contain(Email));

                Assert.That(
                    result.Message,
                    Does.Not.Contain(secret));
            });
        }
    }
}
