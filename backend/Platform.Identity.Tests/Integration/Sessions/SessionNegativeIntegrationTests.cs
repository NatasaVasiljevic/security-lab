using System.Net;
using Platform.Api.Services.Identity;
using Platform.Identity.Tests.Helpers;
using Platform.Identity.Services.Sessions;
using Microsoft.Extensions.Options;
using Platform.Identity.Options.Sessions;

namespace Platform.Identity.Tests.Integration.Sessions;

[TestFixture]
[Category("IDN-02")]
public class SessionNegativeIntegrationTests : IntegrationTestBase
{
    private TimeSpan _activityTimeout;

    [OneTimeSetUp]
    public void ReadActivityTimeout() =>
        _activityTimeout = GetService<IOptions<SessionOptions>>().Value.ActivityTimeout;

    [Test]
    public async Task Me_SessionCookieAfterLogout_ShouldReturn401()
    {
        // Arrange
        var testUser = await UserTestData.AddAsync(Factory, "test@platform.com", "SecurePassword123!");
        var issued = await SessionTestData.CreateAsync(Factory, testUser.Id);
        Client.DefaultRequestHeaders.Add("Cookie", $"{SessionCookie.Name}={issued.RawToken}");
        var logout = await Client.PostAsync("/api/auth/logout", null);

        // Act: the same, old cookie is sent again after the logout
        var response = await Client.GetAsync("/api/auth/me");

        // Assert
        Assert.That(logout.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [Test]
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
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        var session = await SessionTestData.GetAsync(Factory, issued.Session.Id);
        Assert.That(session!.RevokedAt, Is.Not.Null);
    }
}