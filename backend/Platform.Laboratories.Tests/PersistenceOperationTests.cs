using Platform.Laboratories.Infrastructure.Persistence;

namespace Platform.Laboratories.Tests;

public class PersistenceOperationTests
{
    [Test]
    public async Task CompletedOperation_ReturnsItsValue()
    {
        var result = await PersistenceOperation.RunAsync(() => Task.FromResult(42));

        Assert.That(result, Is.EqualTo(new PersistenceResult<int>.Success(42)));
    }

    [Test]
    public async Task SynchronousProviderFailure_ReturnsFailure()
    {
        var result = await PersistenceOperation.RunAsync(() => Task.FromResult(int.Parse("invalid")));

        Assert.That(result, Is.TypeOf<PersistenceResult<int>.Failure>());
    }

    [Test]
    public async Task AsynchronousProviderFailure_ReturnsFailure()
    {
        var result = await PersistenceOperation.RunAsync(FailAsync);

        Assert.That(result, Is.TypeOf<PersistenceResult<int>.Failure>());
    }

    [Test]
    public async Task CanceledProviderTask_ReturnsCanceled()
    {
        var result = await PersistenceOperation.RunAsync(
            () => Task.FromCanceled<int>(new CancellationToken(canceled: true)));

        Assert.That(result, Is.TypeOf<PersistenceResult<int>.Canceled>());
    }

    [Test]
    public async Task PreCanceledRequest_DoesNotCallProvider()
    {
        var called = false;
        var result = await PersistenceOperation.RunAsync(() =>
        {
            called = true;
            return Task.FromResult(42);
        }, new CancellationToken(canceled: true));

        Assert.That(result, Is.TypeOf<PersistenceResult<int>.Canceled>());
        Assert.That(called, Is.False);
    }

    private static async Task<int> FailAsync()
    {
        await Task.Yield();
        return int.Parse("invalid");
    }
}
