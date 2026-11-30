using Platform.Access.Application.Services;
using Platform.Access.Domain.Enums;

namespace Platform.Access.Tests;

[TestFixture]
[Property("RequirementId", "ACC-08")]
public sealed class AccessOperationTests
{
    [Test]
    public async Task ACC08_AccessOperationTimeoutReturnsTimeout()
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
    public async Task ACC08_AccessOperationCancelledReturnsCancelled()
    {
        using var caller = new CancellationTokenSource();
        caller.Cancel();

        var result = await AccessOperation.RunAsync(
            cancellationToken => new ValueTask<int>(Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ContinueWith(_ => 1)),
            TimeSpan.FromSeconds(1),
            caller.Token);

        Assert.That(result.Error?.Code, Is.EqualTo(AccessErrorCode.Cancelled));
    }

    [Test]
    public async Task ACC08_AccessOperationDependencyFailureReturnsDependencyFailure()
    {
        var result = await AccessOperation.RunAsync(
            static cancellationToken => new ValueTask<int>(Task.FromException<int>(
                new InvalidOperationException("controlled dependency failure"))),
            TimeSpan.FromSeconds(1));

        Assert.That(result.Error?.Code, Is.EqualTo(AccessErrorCode.DependencyFailure));
    }
}
