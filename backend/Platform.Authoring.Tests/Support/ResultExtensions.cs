using Platform.Authoring.Domain;

namespace Platform.Authoring.Tests.Support;

/// <summary>Test helpers that turn a result into its value or error code and fail the test when it is the other kind.</summary>
public static class ResultExtensions
{
    public static T Value<T>(this AuthoringResult<T> result)
    {
        Assert.That(result, Is.InstanceOf<AuthoringResult<T>.Success>(), $"expected a success but got {result}");
        return ((AuthoringResult<T>.Success)result).value;
    }

    public static string Code<T>(this AuthoringResult<T> result)
    {
        Assert.That(result, Is.InstanceOf<AuthoringResult<T>.Failure>(), $"expected a failure but got {result}");
        return ((AuthoringResult<T>.Failure)result).code;
    }

    public static void AssertSuccess(this AuthoringResult result) =>
        Assert.That(result, Is.InstanceOf<AuthoringResult.Success>(), $"expected a success but got {result}");

    public static string Code(this AuthoringResult result)
    {
        Assert.That(result, Is.InstanceOf<AuthoringResult.Failure>(), $"expected a failure but got {result}");
        return ((AuthoringResult.Failure)result).code;
    }
}
