using Moq;
using Platform.Identity.Services.PasswordReset;

namespace Platform.Identity.Tests.Services.PasswordReset;

[TestFixture]
[Category("IDN-04")]
public sealed class PasswordResetRequestQueueExpirationTests
{
    private const string Email = "student@example.com";

    private const string FreshEmail = "fresh@example.com";

    private Mock<TimeProvider> _clock =
        new(MockBehavior.Strict);

    private long _timestamp;

    [SetUp]
    public void SetUpClock()
    {
        _timestamp = 0L;

        _clock = new(MockBehavior.Strict);

        _clock
            .SetupGet(provider => provider.TimestampFrequency)
            .Returns(TimeSpan.TicksPerSecond);

        _clock
            .Setup(provider => provider.GetTimestamp())
            .Returns(() => _timestamp);
    }

    private PasswordResetRequestQueue CreateQueue()
    {
        return new PasswordResetRequestQueue(
            _clock.Object);
    }

    [TestCase(0)]
    [TestCase(1)]
    [TestCase(60)]
    [TestCase(299)]
    public async Task ReadAllAsync_RequestWithinLifetime_ShouldReturnRequest(
        int elapsedSeconds)
    {
        // Arrange
        PasswordResetRequestQueue queue = CreateQueue();

        Assert.That(
            queue.TryEnqueue(Email),
            Is.True);

        _timestamp =
            TimeSpan.FromSeconds(elapsedSeconds).Ticks;

        using CancellationTokenSource timeout =
            new(TimeSpan.FromSeconds(10));

        await using IAsyncEnumerator<string> reader =
            queue.ReadAllAsync(timeout.Token)
                .GetAsyncEnumerator();

        // Act
        bool hasValue = await reader.MoveNextAsync();

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(hasValue, Is.True);

            Assert.That(
                reader.Current,
                Is.EqualTo(Email));
        });
    }

    [TestCase(300)]
    [TestCase(301)]
    [TestCase(600)]
    [TestCase(1800)]
    public async Task ReadAllAsync_ExpiredRequest_ShouldSkipAndReturnFreshRequest(
        int elapsedSeconds)
    {
        // Arrange
        PasswordResetRequestQueue queue = CreateQueue();

        Assert.That(
            queue.TryEnqueue(Email),
            Is.True);

        _timestamp =
            TimeSpan.FromSeconds(elapsedSeconds).Ticks;

        Assert.That(
            queue.TryEnqueue(FreshEmail),
            Is.True);

        using CancellationTokenSource timeout =
            new(TimeSpan.FromSeconds(10));

        await using IAsyncEnumerator<string> reader =
            queue.ReadAllAsync(timeout.Token)
                .GetAsyncEnumerator();

        // Act
        bool hasValue = await reader.MoveNextAsync();

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(hasValue, Is.True);

            Assert.That(
                reader.Current,
                Is.EqualTo(FreshEmail));

            Assert.That(
                reader.Current,
                Is.Not.EqualTo(Email));
        });
    }

    [Test]
    public async Task ReadAllAsync_OneTickBeforeExpiry_ShouldReturnRequest()
    {
        // Arrange
        PasswordResetRequestQueue queue = CreateQueue();

        Assert.That(
            queue.TryEnqueue(Email),
            Is.True);

        _timestamp =
            TimeSpan.FromMinutes(5).Ticks - 1L;

        using CancellationTokenSource timeout =
            new(TimeSpan.FromSeconds(10));

        await using IAsyncEnumerator<string> reader =
            queue.ReadAllAsync(timeout.Token)
                .GetAsyncEnumerator();

        // Act
        bool hasValue = await reader.MoveNextAsync();

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(hasValue, Is.True);

            Assert.That(
                reader.Current,
                Is.EqualTo(Email));
        });
    }

    [Test]
    public async Task ReadAllAsync_ExpiredRequests_ShouldPreserveFreshRequestOrder()
    {
        // Arrange
        PasswordResetRequestQueue queue = CreateQueue();

        Assert.That(
            queue.TryEnqueue("expired1@example.com"),
            Is.True);

        Assert.That(
            queue.TryEnqueue("expired2@example.com"),
            Is.True);

        _timestamp =
            TimeSpan.FromMinutes(5).Ticks;

        string[] expected =
        [
            "fresh1@example.com",
            "fresh2@example.com",
            "fresh3@example.com"
        ];

        foreach (string email in expected)
        {
            Assert.That(
                queue.TryEnqueue(email),
                Is.True);
        }

        using CancellationTokenSource timeout =
            new(TimeSpan.FromSeconds(10));

        List<string> received = new();

        await using IAsyncEnumerator<string> reader =
            queue.ReadAllAsync(timeout.Token)
                .GetAsyncEnumerator();

        // Act
        for (int index = 0;
             index < expected.Length;
             index++)
        {
            bool hasValue =
                await reader.MoveNextAsync();

            Assert.That(hasValue, Is.True);

            received.Add(reader.Current);
        }

        // Assert
        Assert.That(
            received,
            Is.EqualTo(expected));
    }

    [Test]
    public async Task ReadAllAsync_NegativeElapsedTime_ShouldRejectInvalidRequest()
    {
        // Arrange
        _timestamp =
            TimeSpan.FromMinutes(10).Ticks;

        PasswordResetRequestQueue queue = CreateQueue();

        Assert.That(
            queue.TryEnqueue(Email),
            Is.True);

        _timestamp =
            TimeSpan.FromMinutes(9).Ticks;

        Assert.That(
            queue.TryEnqueue(FreshEmail),
            Is.True);

        using CancellationTokenSource timeout =
            new(TimeSpan.FromSeconds(10));

        await using IAsyncEnumerator<string> reader =
            queue.ReadAllAsync(timeout.Token)
                .GetAsyncEnumerator();

        // Act
        bool hasValue = await reader.MoveNextAsync();

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(hasValue, Is.True);

            Assert.That(
                reader.Current,
                Is.EqualTo(FreshEmail));
        });
    }

    [Test]
    public async Task ReadAllAsync_AllRequestsExpired_ShouldWaitForFreshRequest()
    {
        // Arrange
        PasswordResetRequestQueue queue = CreateQueue();

        Assert.That(
            queue.TryEnqueue(Email),
            Is.True);

        _timestamp =
            TimeSpan.FromMinutes(5).Ticks;

        using CancellationTokenSource timeout =
            new(TimeSpan.FromSeconds(10));

        await using IAsyncEnumerator<string> reader =
            queue.ReadAllAsync(timeout.Token)
                .GetAsyncEnumerator();

        // Act
        Task<bool> pendingRead =
            reader.MoveNextAsync().AsTask();

        bool completedBeforeFreshRequest =
            pendingRead.IsCompleted;

        bool accepted =
            queue.TryEnqueue(FreshEmail);

        bool hasValue =
            await pendingRead.WaitAsync(timeout.Token);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(
                completedBeforeFreshRequest,
                Is.False);

            Assert.That(accepted, Is.True);

            Assert.That(hasValue, Is.True);

            Assert.That(
                reader.Current,
                Is.EqualTo(FreshEmail));
        });
    }

    [Test]
    public async Task ReadAllAsync_ExpiredRequestsAndCancellation_ShouldStopReading()
    {
        // Arrange
        PasswordResetRequestQueue queue = CreateQueue();

        Assert.That(
            queue.TryEnqueue(Email),
            Is.True);

        _timestamp =
            TimeSpan.FromMinutes(5).Ticks;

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
}
