using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Platform.Identity.Interfaces.Credentials;
using Platform.Identity.Options.Login;
using Platform.Identity.Services.Credentials;
using Platform.Identity.Testing;
using Platform.Identity.Tests.Helpers;

namespace Platform.Identity.Tests.Integration.Login;

// IDN-05 through the real Platform.Api host: a failed login takes as long as a wrong password on an existing
// account, so the response time does not reveal whether an e-mail has an account, is locked or has a broken hash.
// The class host uses BCrypt at cost 10 (about 60 ms a check) instead of the base host's cost 4, so BCrypt dominates
// the HTTP and database noise. It also lifts the per-IP login limiter and raises the lockout threshold, so that
// neither answers instead of the password check.
[TestFixture]
[Category("IDN-05")]
[NonParallelizable]
public sealed class LoginTimingIntegrationTests : IntegrationTestBase
{
    private const string Password = "Str0ng-Password!2026";
    private const string WrongPassword = "Wr0ng-Password!2026";
    private const int WarmUpPairs = 2;
    // The reference account gets WarmUpPairs + MeasuredPairs = 9 wrong passwords per test, under the limit of 20.
    private const int MeasuredPairs = 7;

    private readonly BCryptPasswordHasher _hasher = new(workFactor: 10);
    private WebApplicationFactory<Program> _host = null!;
    private HttpClient _client = null!;

    [OneTimeSetUp]
    public void CreateTimingHost()
    {
        _host = Factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("RateLimiting:Login:PermitLimit", "1000");
            builder.UseSetting("Identity:Lockout:MaxFailedAccessAttempts", "20");
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IPasswordHasher>();
                services.AddSingleton<IPasswordHasher>(_hasher);
            });
        });
        _client = _host.CreateCsrfClient();

        // If the setting were ignored, the reference account would lock part way through and a test would compare
        // a locked account with a locked account.
        var maxAttempts = _host.Services.GetRequiredService<IOptions<IdentityLockoutOptions>>()
            .Value.MaxFailedAccessAttempts;
        Assert.That(maxAttempts, Is.GreaterThan(WarmUpPairs + MeasuredPairs));
    }

    [OneTimeTearDown]
    public async Task DisposeTimingHost()
    {
        _client.Dispose();
        await _host.DisposeAsync();
    }

    [Test]
    public async Task Login_UnknownEmail_ShouldTakeAsLongAsAWrongPassword()
    {
        // Arrange
        var (referenceId, referenceEmail) = await CreateAccountAsync();
        var unknownEmail = NewEmail();

        // Act
        var timing = await MeasureAsync((unknownEmail, Password), (referenceEmail, WrongPassword));

        // Assert
        AssertSameTime(timing);
        await AssertNotLockedAsync(referenceId);
    }

    [Test]
    public async Task Login_LockedAccount_ShouldTakeAsLongAsAWrongPassword()
    {
        // Arrange
        var (referenceId, referenceEmail) = await CreateAccountAsync();
        var (lockedId, lockedEmail) = await CreateAccountAsync();
        await UserTestData.LockAsync(Factory, lockedId);

        // Act
        // The correct password: a locked account must not answer faster, and must not let it through either.
        var timing = await MeasureAsync((lockedEmail, Password), (referenceEmail, WrongPassword));

        // Assert
        AssertSameTime(timing);
        await AssertNotLockedAsync(referenceId);
    }

    [Test]
    public async Task Login_AccountWithMalformedHash_ShouldTakeAsLongAsAWrongPassword()
    {
        // Arrange
        var (referenceId, referenceEmail) = await CreateAccountAsync();
        var (brokenId, brokenEmail) = await CreateAccountAsync();
        await UserTestData.SetPasswordHashAsync(Factory, brokenId, "not-a-bcrypt-hash");

        // Act
        var timing = await MeasureAsync((brokenEmail, Password), (referenceEmail, WrongPassword));

        // Assert
        AssertSameTime(timing);
        await AssertNotLockedAsync(referenceId);
    }

    // Probe and reference requests alternate, so both run under the same load. Only the POST itself is timed.
    private async Task<Timing> MeasureAsync(
        (string Email, string Password) probe, (string Email, string Password) reference)
    {
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < WarmUpPairs; i++)
        {
            statuses.Add((await LoginAsync(probe)).Status);
            statuses.Add((await LoginAsync(reference)).Status);
        }

        var probeTicks = new long[MeasuredPairs];
        var referenceTicks = new long[MeasuredPairs];
        for (var i = 0; i < MeasuredPairs; i++)
        {
            (var status, probeTicks[i]) = await LoginAsync(probe);
            statuses.Add(status);
            (status, referenceTicks[i]) = await LoginAsync(reference);
            statuses.Add(status);
        }

        return new Timing(statuses, Median(probeTicks), Median(referenceTicks));
    }

    private async Task<(HttpStatusCode Status, long Ticks)> LoginAsync((string Email, string Password) login)
    {
        var stopwatch = Stopwatch.StartNew();
        using var response = await _client.PostAsJsonAsync(
            "/api/auth/login", new { email = login.Email, password = login.Password });
        var ticks = stopwatch.ElapsedTicks;
        return (response.StatusCode, ticks);
    }

    private static void AssertSameTime(Timing timing)
    {
        var ratio = timing.ProbeMedian / timing.ReferenceMedian;
        var medians = $"Median of the probe: {Milliseconds(timing.ProbeMedian):F1} ms, " +
                      $"median of a wrong password: {Milliseconds(timing.ReferenceMedian):F1} ms (ratio {ratio:F3}).";
        // Printed on success too, so the logs show the margin.
        TestContext.Out.WriteLine(medians);
        Assert.Multiple(() =>
        {
            Assert.That(timing.Statuses, Is.All.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(ratio, Is.InRange(0.5, 2.0), medians);
        });
    }

    // The reference must have stayed a wrong password on an unlocked account for the whole run, so a test never
    // compares against a locked account.
    private static async Task AssertNotLockedAsync(Guid referenceId)
    {
        var reference = await UserTestData.GetAsync(Factory, referenceId);
        Assert.That(reference!.LockoutEnd, Is.Null);
        Assert.That(reference.FailedLoginCount, Is.EqualTo(WarmUpPairs + MeasuredPairs));
    }

    // An account whose stored hash costs 10, like the dummy hash of the class host's hasher. UserTestData.AddAsync
    // hashes with the base host's hasher (cost 4), so the hash is replaced right after.
    private async Task<(Guid Id, string Email)> CreateAccountAsync()
    {
        var account = await UserTestData.AddAsync(Factory, NewEmail(), Password);
        await UserTestData.SetPasswordHashAsync(Factory, account.Id, _hasher.Hash(Password));
        return (account.Id, account.Email);
    }

    // Lowercase, the form CredentialVerifier.NormalizeEmail looks up.
    private static string NewEmail() => $"timing-{Guid.NewGuid():N}@example.com";

    private static double Median(long[] ticks)
    {
        var sorted = ticks.Order().ToArray();
        return sorted[sorted.Length / 2];
    }

    private static double Milliseconds(double ticks) => ticks * 1000.0 / Stopwatch.Frequency;

    private sealed record Timing(IReadOnlyList<HttpStatusCode> Statuses, double ProbeMedian, double ReferenceMedian);
}
