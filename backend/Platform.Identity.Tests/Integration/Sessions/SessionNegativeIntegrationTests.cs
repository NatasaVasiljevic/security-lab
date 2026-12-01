using System.Net;
using Platform.Identity.Tests.Helpers;
using Platform.Identity.Services.Sessions;
using Microsoft.Extensions.Options;
using Platform.Identity.Options.Sessions;

namespace Platform.Identity.Tests.Integration.Sessions;

[TestFixture]
[NonParallelizable]
[Category("IDN-02")]
[Category("US-24")]
public class SessionNegativeIntegrationTests : IntegrationTestBase
{
    private TimeSpan _activityTimeout;

    [OneTimeSetUp]
    public void ReadActivityTimeout() =>
        _activityTimeout = GetService<IOptions<SessionOptions>>().Value.ActivityTimeout;

    [Test]
    public async Task Me_SessionCookieAfterLogout_ShouldReturn401()
    {
        // Arrange: the cookie works before the logout
        var testUser = await UserTestData.AddAsync(Factory, "test@platform.com", "SecurePassword123!");
        var issued = await SessionTestData.CreateAsync(Factory, testUser.Id);
        Client.DefaultRequestHeaders.Add("Cookie", $"{SessionCookie.Name}={issued.RawToken}");
        var beforeLogout = await Client.GetAsync("/api/auth/me");
        var logout = await Client.PostAsync("/api/auth/logout", null);

        // Act: the same, old cookie is sent again after the logout
        var response = await Client.GetAsync("/api/auth/me");

        // Assert
        Assert.That(beforeLogout.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(logout.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
        await AssertSessionInvalidAsync(response);
    }

    [Test]
    [Category("US-14")]
    public async Task Me_SessionInactiveLongerThanTheActivityTimeout_ShouldReturn401_AndRevokeTheSession()
    {
        // Arrange
        var testUser = await UserTestData.AddAsync(Factory, "test@platform.com", "SecurePassword123!");
        var issued = await SessionTestData.CreateAsync(Factory, testUser.Id);

        // US-14: still inside the absolute lifetime, but the last request is past the inactivity timeout
        await SessionTestData.SetLastActivityAsync(
            Factory, issued.Session.Id, DateTimeOffset.UtcNow - _activityTimeout - TimeSpan.FromMinutes(1));
        Client.DefaultRequestHeaders.Add("Cookie", $"{SessionCookie.Name}={issued.RawToken}");

        // Act
        var response = await Client.GetAsync("/api/auth/me");

        // Assert
        await AssertSessionInvalidAsync(response);
        var session = await SessionTestData.GetAsync(Factory, issued.Session.Id);
        Assert.That(session!.RevokedAt, Is.Not.Null);
    }

    // 401 session_invalid, and the rejected session cookie is expired in the response.
    private static async Task AssertSessionInvalidAsync(HttpResponseMessage response)
    {
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(await response.Content.ReadAsStringAsync(), Does.Contain("session_invalid"));
        var cleared = response.Headers.TryGetValues("Set-Cookie", out var cookies)
            && cookies.Any(cookie => cookie.StartsWith($"{SessionCookie.Name}=", StringComparison.Ordinal)
                                     && cookie.Contains("1970", StringComparison.Ordinal));
        Assert.That(cleared, Is.True, "the rejected cookie is expired");
    }
}
