using System.Diagnostics;
using Platform.Identity.Services.Credentials;

namespace Platform.Identity.Tests.Services.Credentials;

// Work factor 10 so that BCrypt, not the test overhead, dominates the measurement.
[TestFixture]
[Category("IDN-05")]
public sealed class BCryptPasswordHasherTests
{
    private const string Password = "correct horse battery staple";
    private const string WrongPassword = "wrong password";
    private const int Runs = 5;

    [TestCase(null)]
    [TestCase("not-a-bcrypt-hash")]
    [TestCase("")]
    [TestCase("$")]
    [TestCase("$2a$")]
    [TestCase("$2a$10$tooShort")]
    [TestCase("$2a$ab$abcdefghijklmnopqrstuv")]
    public void Verify_MalformedHash_ShouldTakeAsLongAsAWrongPassword(string? malformedHash)
    {
        // Arrange
        var hasher = new BCryptPasswordHasher(workFactor: 10);
        var realHash = hasher.Hash(Password);
        // Warm-up, so the JIT is not part of the measurement.
        hasher.Verify(Password, malformedHash);
        hasher.Verify(WrongPassword, realHash);
        var malformedTicks = new long[Runs];
        var wrongPasswordTicks = new long[Runs];

        // Act
        // The two measurements alternate, so both run under the same machine load.
        for (var i = 0; i < Runs; i++)
        {
            malformedTicks[i] = ElapsedTicks(() => hasher.Verify(Password, malformedHash));
            wrongPasswordTicks[i] = ElapsedTicks(() => hasher.Verify(WrongPassword, realHash));
        }

        // Assert
        // Lower bound only: the work cannot take less time than it needs, so the check stays stable on a busy machine.
        var malformedMedian = Median(malformedTicks);
        var wrongPasswordMedian = Median(wrongPasswordTicks);
        Assert.That(
            malformedMedian,
            Is.GreaterThanOrEqualTo(0.5 * wrongPasswordMedian),
            $"Median of a malformed hash: {Milliseconds(malformedMedian):F3} ms, " +
            $"median of a wrong password: {Milliseconds(wrongPasswordMedian):F3} ms " +
            $"(ratio {malformedMedian / wrongPasswordMedian:F4}).");
    }

    [TestCase(null)]
    [TestCase("not-a-bcrypt-hash")]
    [TestCase("")]
    [TestCase("$")]
    [TestCase("$2a$")]
    [TestCase("$2a$10$tooShort")]
    [TestCase("$2a$ab$abcdefghijklmnopqrstuv")]
    public void Verify_MalformedHash_ShouldReturnFalse(string? malformedHash)
    {
        // Arrange
        var hasher = new BCryptPasswordHasher(workFactor: 10);

        // Act
        var matches = hasher.Verify(Password, malformedHash);

        // Assert
        Assert.That(matches, Is.False);
    }

    [TestCase(4)]
    [TestCase(10)]
    public void Verify_CorrectPasswordAtWorkFactor_ShouldReturnTrue(int workFactor)
    {
        // Arrange
        var hasher = new BCryptPasswordHasher(workFactor);
        var hash = hasher.Hash(Password);

        // Act
        var matches = hasher.Verify(Password, hash);

        // Assert
        Assert.That(matches, Is.True);
    }

    [Test]
    public void Constructor_WorkFactor10_ShouldHashTheDummyPasswordUpFront()
    {
        // Arrange
        // Warm-up construction and check, so the JIT is not part of the measurement.
        var warmUp = new BCryptPasswordHasher(workFactor: 10);
        warmUp.Verify(WrongPassword, warmUp.Hash(Password));

        // Act
        var stopwatch = Stopwatch.StartNew();
        var hasher = new BCryptPasswordHasher(workFactor: 10);
        var constructorTicks = stopwatch.ElapsedTicks;
        // Yardstick: one BCrypt check on the same hasher.
        var realHash = hasher.Hash(Password);
        var wrongPasswordTicks = new long[Runs];
        for (var i = 0; i < Runs; i++)
            wrongPasswordTicks[i] = ElapsedTicks(() => hasher.Verify(WrongPassword, realHash));

        // Assert
        // Lower bound only: hashing the dummy password cannot take less time than the work it does.
        var wrongPasswordMedian = Median(wrongPasswordTicks);
        Assert.That(
            constructorTicks,
            Is.GreaterThanOrEqualTo(0.5 * wrongPasswordMedian),
            $"Constructor: {Milliseconds(constructorTicks):F3} ms, " +
            $"median of a wrong password: {Milliseconds(wrongPasswordMedian):F3} ms " +
            $"(ratio {constructorTicks / wrongPasswordMedian:F4}).");
    }

    private static long ElapsedTicks(Func<bool> verify)
    {
        var stopwatch = Stopwatch.StartNew();
        verify();
        return stopwatch.ElapsedTicks;
    }

    private static double Median(long[] ticks)
    {
        var sorted = ticks.Order().ToArray();
        return sorted[sorted.Length / 2];
    }

    private static double Milliseconds(double ticks) => ticks * 1000.0 / Stopwatch.Frequency;
}
