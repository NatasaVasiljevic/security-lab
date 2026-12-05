using Platform.Identity.Helpers.Accounts;
using Platform.Identity.Models.Accounts;

namespace Platform.Identity.Tests.Services.Accounts;

[TestFixture]
[Category("IDN-05")]
public sealed class AccountOperationTests
{
    [Test]
    public async Task Run_CompletedDependency_ReturnsSuccessWithValue()
    {
        // Arrange
        const int expected = 42;

        // Act
        var result = await AccountOperation.RunAsync(() => Task.FromResult(expected));

        // Assert
        Assert.That(result, Is.EqualTo(new AccountOperationResult<int>.Success(expected)));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task Run_FailedDependency_ReturnsFailure(bool asynchronous)
    {
        // Arrange
        Func<Task<int>> dependency = asynchronous
            ? FailedReadAsync
            : () => Task.FromResult(int.Parse("unavailable"));

        // Act
        var result = await AccountOperation.RunAsync(dependency);

        // Assert
        Assert.That(result, Is.TypeOf<AccountOperationResult<int>.Failure>());
    }

    [Test]
    public async Task Run_CallerAlreadyCanceled_ReturnsCanceledWithoutCallingDependency()
    {
        // Arrange
        var called = false;
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        // Act
        var result = await AccountOperation.RunAsync(() =>
        {
            called = true;
            return Task.FromResult(42);
        }, cancellation.Token);

        // Assert
        Assert.That(result, Is.TypeOf<AccountOperationResult<int>.Canceled>());
        Assert.That(called, Is.False);
    }

    [Test]
    public async Task Run_DependencyCanceled_ReturnsCanceled()
    {
        // Arrange
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        // Act
        var result = await AccountOperation.RunAsync(() => Task.FromCanceled<int>(cancellation.Token));

        // Assert
        Assert.That(result, Is.TypeOf<AccountOperationResult<int>.Canceled>());
    }

    private static async Task<int> FailedReadAsync()
    {
        await Task.Yield();
        return int.Parse("unavailable");
    }
}
