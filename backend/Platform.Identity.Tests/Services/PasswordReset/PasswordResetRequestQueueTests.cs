using Moq;
using Platform.Identity.Services.PasswordReset;

namespace Platform.Identity.Tests.Services.PasswordReset;

[TestFixture]
[Category("IDN-04")]
public sealed class PasswordResetRequestQueueTests
{
    private const int QueueCapacity = 128;

    private static PasswordResetRequestQueue CreateQueue()
    {
        Mock<TimeProvider> clock = new(MockBehavior.Strict);

        clock
            .SetupGet(provider => provider.TimestampFrequency)
            .Returns(TimeSpan.TicksPerSecond);

        clock
            .Setup(provider => provider.GetTimestamp())
            .Returns(0L);

        return new PasswordResetRequestQueue(clock.Object);
    }

    [TestCase("")]
    [TestCase(" ")]
    [TestCase("   ")]
    [TestCase("\t")]
    public void TryEnqueue_InvalidInput_ShouldReject(
        string email)
    {
        // Arrange
        PasswordResetRequestQueue queue = CreateQueue();

        // Act
        bool accepted = queue.TryEnqueue(email);

        // Assert
        Assert.That(accepted, Is.False);
    }

    [TestCase(255)]
    [TestCase(256)]
    [TestCase(1024)]
    public void TryEnqueue_OversizedInput_ShouldReject(
        int length)
    {
        // Arrange
        PasswordResetRequestQueue queue = CreateQueue();

        string email = new('a', length);

        // Act
        bool accepted = queue.TryEnqueue(email);

        // Assert
        Assert.That(accepted, Is.False);
    }

    [Test]
    public async Task TryEnqueue_ValidInput_ShouldPreserveValue()
    {
        // Arrange
        PasswordResetRequestQueue queue = CreateQueue();

        string email = "student@example.com";

        using CancellationTokenSource cancellation =
            new(TimeSpan.FromSeconds(10));

        // Act
        bool accepted = queue.TryEnqueue(email);

        await using IAsyncEnumerator<string> reader =
            queue.ReadAllAsync(cancellation.Token)
                .GetAsyncEnumerator();

        bool hasValue = await reader.MoveNextAsync();

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(accepted, Is.True);
            Assert.That(hasValue, Is.True);
            Assert.That(reader.Current, Is.EqualTo(email));
        });
    }

    [Test]
    public async Task ReadAllAsync_MultipleRequests_ShouldPreserveFifoOrder()
    {
        // Arrange
        PasswordResetRequestQueue queue = CreateQueue();

        string[] expected =
        [
            "first@example.com",
            "second@example.com",
            "third@example.com"
        ];

        foreach (string email in expected)
        {
            Assert.That(
                queue.TryEnqueue(email),
                Is.True);
        }

        using CancellationTokenSource cancellation =
            new(TimeSpan.FromSeconds(10));

        List<string> received = new();

        // Act
        await using IAsyncEnumerator<string> reader =
            queue.ReadAllAsync(cancellation.Token)
                .GetAsyncEnumerator();

        for (int index = 0;
             index < expected.Length;
             index++)
        {
            bool hasValue = await reader.MoveNextAsync();

            Assert.That(hasValue, Is.True);

            received.Add(reader.Current);
        }

        // Assert
        Assert.That(received, Is.EqualTo(expected));
    }

    [Test]
    public void TryEnqueue_FullQueue_ShouldRejectAdditionalRequest()
    {
        // Arrange
        PasswordResetRequestQueue queue = CreateQueue();

        for (int index = 0;
             index < QueueCapacity;
             index++)
        {
            bool accepted = queue.TryEnqueue(
                $"student{index}@example.com");

            Assert.That(accepted, Is.True);
        }

        // Act
        bool overflowAccepted = queue.TryEnqueue(
            "overflow@example.com");

        // Assert
        Assert.That(overflowAccepted, Is.False);
    }

    [Test]
    public async Task TryEnqueue_FullQueue_ShouldPreservePreviouslyAcceptedRequests()
    {
        // Arrange
        PasswordResetRequestQueue queue = CreateQueue();

        List<string> expected = new();

        for (int index = 0;
             index < QueueCapacity;
             index++)
        {
            string email =
                $"student{index}@example.com";

            expected.Add(email);

            Assert.That(
                queue.TryEnqueue(email),
                Is.True);
        }

        using CancellationTokenSource cancellation =
            new(TimeSpan.FromSeconds(10));

        // Act
        bool overflowAccepted = queue.TryEnqueue(
            "overflow@example.com");

        List<string> received = new();

        await using IAsyncEnumerator<string> reader =
            queue.ReadAllAsync(cancellation.Token)
                .GetAsyncEnumerator();

        for (int index = 0;
             index < QueueCapacity;
             index++)
        {
            bool hasValue = await reader.MoveNextAsync();

            Assert.That(hasValue, Is.True);

            received.Add(reader.Current);
        }

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(overflowAccepted, Is.False);
            Assert.That(received, Is.EqualTo(expected));
        });
    }

    [Test]
    public async Task TryEnqueue_CapacityBecomesAvailable_ShouldAcceptNewRequest()
    {
        // Arrange
        PasswordResetRequestQueue queue = CreateQueue();

        for (int index = 0;
             index < QueueCapacity;
             index++)
        {
            Assert.That(
                queue.TryEnqueue(
                    $"student{index}@example.com"),
                Is.True);
        }

        using CancellationTokenSource cancellation =
            new(TimeSpan.FromSeconds(10));

        await using IAsyncEnumerator<string> reader =
            queue.ReadAllAsync(cancellation.Token)
                .GetAsyncEnumerator();

        // Act
        bool rejectedBeforeRead = !queue.TryEnqueue(
            "additional@example.com");

        bool hasValue = await reader.MoveNextAsync();

        bool acceptedAfterRead = queue.TryEnqueue(
            "additional@example.com");

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(rejectedBeforeRead, Is.True);
            Assert.That(hasValue, Is.True);
            Assert.That(acceptedAfterRead, Is.True);
        });
    }

    [Test]
    public async Task TryEnqueue_ConcurrentProducers_ShouldRespectCapacity()
    {
        // Arrange
        PasswordResetRequestQueue queue = CreateQueue();

        int requestCount = QueueCapacity * 2;

        TaskCompletionSource<bool> start =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        List<Task<bool>> producers = new();

        for (int index = 0;
             index < requestCount;
             index++)
        {
            string email =
                $"student{index}@example.com";

            producers.Add(
                Task.Run(async () =>
                {
                    await start.Task;

                    return queue.TryEnqueue(email);
                }));
        }

        // Act
        start.TrySetResult(true);

        bool[] results =
            await Task.WhenAll(producers)
                .WaitAsync(TimeSpan.FromSeconds(10));

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(
                results.Count(accepted => accepted),
                Is.EqualTo(QueueCapacity));

            Assert.That(
                results.Count(accepted => !accepted),
                Is.EqualTo(QueueCapacity));
        });
    }

    [Test]
    public async Task ReadAllAsync_EmptyQueueAndCancelledReader_ShouldPropagateCancellation()
    {
        // Arrange
        PasswordResetRequestQueue queue = CreateQueue();

        using CancellationTokenSource cancellation = new();

        await using IAsyncEnumerator<string> reader =
            queue.ReadAllAsync(cancellation.Token)
                .GetAsyncEnumerator();

        Task<bool> pendingRead =
            reader.MoveNextAsync().AsTask();

        // Act
        cancellation.Cancel();

        // Assert
        await Assert.ThrowsAsync(
            Is.InstanceOf<OperationCanceledException>(),
            async () =>
            {
                await pendingRead.WaitAsync(
                    TimeSpan.FromSeconds(10));
            });
    }

    [Test]
    public async Task ReadAllAsync_EmptyQueueReceivesRequest_ShouldReleaseWaitingReader()
    {
        // Arrange
        PasswordResetRequestQueue queue = CreateQueue();

        using CancellationTokenSource cancellation =
            new(TimeSpan.FromSeconds(10));

        await using IAsyncEnumerator<string> reader =
            queue.ReadAllAsync(cancellation.Token)
                .GetAsyncEnumerator();

        Task<bool> pendingRead =
            reader.MoveNextAsync().AsTask();

        Assert.That(pendingRead.IsCompleted, Is.False);

        // Act
        bool accepted = queue.TryEnqueue(
            "student@example.com");

        bool hasValue = await pendingRead.WaitAsync(
            TimeSpan.FromSeconds(10));

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(accepted, Is.True);
            Assert.That(hasValue, Is.True);

            Assert.That(
                reader.Current,
                Is.EqualTo("student@example.com"));
        });
    }
}
