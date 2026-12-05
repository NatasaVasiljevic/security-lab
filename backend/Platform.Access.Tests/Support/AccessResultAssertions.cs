using Platform.Access.Contracts;
using Platform.Access.Domain.Models;

namespace Platform.Access.Tests;

internal static class AccessResultAssertions
{
    internal static T RequireValue<T>(this AccessResult<T> result)
    {
        Assert.That(result.Error, Is.Null, result.Error?.Message);
        Assert.That(result.Value, Is.Not.Null);
        return result.Value!;
    }

    internal static async ValueTask<EvaluationSnapshot> LoadSnapshotAsync(
        this IEvaluationSnapshotLoader loader, AccessRequest request, CancellationToken cancellationToken) =>
        (await loader.LoadAsync(request, cancellationToken)).RequireValue();
}
