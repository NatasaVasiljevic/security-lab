using Platform.Assignments.Domain.Results;

namespace Platform.Tests.Assignments;

// ASN-06 TIM 15
[TestFixture]
public sealed class ResultTests
{
    [Test]
    public void Ok_ReturnsSuccessWithValue()
    {
        var result = Result<int, string>.Ok(42);

        var value = result is Result<int, string>.Success success ? success.Value : -1;

        Assert.That(value, Is.EqualTo(42));
    }

    [Test]
    public void Fail_ReturnsFailureWithError()
    {
        var result = Result<int, string>.Fail("broken");

        var error = result is Result<int, string>.Failure failure ? failure.Error : null;

        Assert.That(error, Is.EqualTo("broken"));
    }
}
