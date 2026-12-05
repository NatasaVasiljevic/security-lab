using Platform.SessionSecurity.Domain;

// IDN-11 TIM 09
namespace Platform.Tests.SessionSecurity.Domain;

[TestFixture]
public sealed class ResultTests
{
    private const string FailureCode = "SessionNotFound";

    [Test]
    public void Ok_ReturnsSuccessWithoutError()
    {
        var result = Result.Ok();

        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccess, Is.True);
            Assert.That(result.Error, Is.Empty);
        });
    }

    [Test]
    public void Fail_WhenCodeIsGiven_ReturnsFailureWithThatCode()
    {
        var result = Result.Fail(FailureCode);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccess, Is.False);
            Assert.That(result.Error, Is.EqualTo(FailureCode));
        });
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("   ")]
    public void Fail_WhenCodeIsMissing_ReturnsUnspecified(string? code)
    {
        var result = Result.Fail(code);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccess, Is.False);
            Assert.That(result.Error, Is.EqualTo(ResultCodes.Unspecified));
        });
    }

    [Test]
    public void OkOfT_WhenValueIsGiven_ReturnsSuccessWithValue()
    {
        var result = Result<string>.Ok("value");

        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccess, Is.True);
            Assert.That(result.Value, Is.EqualTo("value"));
            Assert.That(result.Error, Is.Empty);
        });
    }

    [Test]
    public void OkOfT_WhenValueIsNull_ReturnsUnspecifiedFailure()
    {
        var result = Result<string>.Ok(null);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccess, Is.False);
            Assert.That(result.Value, Is.Null);
            Assert.That(result.Error, Is.EqualTo(ResultCodes.Unspecified));
        });
    }

    [Test]
    public void FailOfT_WhenCodeIsGiven_ReturnsFailureWithoutValue()
    {
        var result = Result<int>.Fail(FailureCode);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccess, Is.False);
            Assert.That(result.Value, Is.Zero);
            Assert.That(result.Error, Is.EqualTo(FailureCode));
        });
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("   ")]
    public void FailOfT_WhenCodeIsMissing_ReturnsUnspecified(string? code)
    {
        var result = Result<string>.Fail(code);

        Assert.That(result.Error, Is.EqualTo(ResultCodes.Unspecified));
    }
}
