using Platform.Access.Application.Services;
using Platform.Access.Domain.Enums;

namespace Platform.Access.Tests;

[TestFixture]
[Property("RequirementId", "ACC-05")]
public sealed class AccessOperationTests
{
    [Test]
    public async Task ACC05_AccessOperationTimeoutReturnsTimeout()
    {
        var operation = AccessOperation.RunAsync<int>(
            async cancellationToken =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                return 1;
            },
            TimeSpan.FromMilliseconds(20));

        var result = await operation;

        Assert.That(result.Error?.Code, Is.EqualTo(AccessErrorCode.Timeout));
    }

    [Test]
    public async Task ACC05_AccessOperationActiveCancellationReturnsCancelled()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var caller = new CancellationTokenSource();

        var operation = AccessOperation.RunAsync(
            async cancellationToken =>
            {
                started.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                return 1;
            },
            TimeSpan.FromSeconds(1),
            caller.Token).AsTask();

        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        caller.Cancel();
        var result = await operation.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.That(result.Error?.Code, Is.EqualTo(AccessErrorCode.Cancelled));
    }

    [Test]
    public async Task ACC05_AccessOperationDependencyFailureReturnsDependencyFailure()
    {
        var result = await AccessOperation.RunAsync(
            static cancellationToken => new ValueTask<int>(Task.FromException<int>(
                new InvalidOperationException("controlled dependency failure"))),
            TimeSpan.FromSeconds(1));

        Assert.That(result.Error?.Code, Is.EqualTo(AccessErrorCode.DependencyFailure));
    }
}
