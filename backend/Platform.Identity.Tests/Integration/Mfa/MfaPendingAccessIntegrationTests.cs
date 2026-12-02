using System.Net;
using Platform.Api.Services.Identity;
using Platform.Identity.Enums;
using Platform.Identity.Tests.Helpers;
using Platform.Identity.Services.Sessions;

namespace Platform.Identity.Tests.Integration.Mfa;

[TestFixture]
[Category("US-19")]
[NonParallelizable]
public sealed class MfaPendingAccessIntegrationTests : MfaIntegrationTestBase
{
    [TestCase("/api/auth/me")]
    [TestCase("/api/auth/sessions")]
    [TestCase("/api/authoring/templates")]
    public async Task Get_MfaPendingSession_ReturnsUnauthorized(string url)
    {
        // Arrange
        var user = await UserTestData.AddAsync(Factory, "mfa-pending@example.com", "Password123!");
        var issued = await SessionTestData.CreateAsync(Factory, user.Id, AuthLevel.MfaPending);
        Client.DefaultRequestHeaders.Add("Cookie", $"{SessionCookie.Name}={issued.RawToken}");

        // Act
        var response = await Client.GetAsync(url);

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    // Positive control: the same routes do not answer 401 to an Active session, so the 401 above comes from MfaPending.
    [TestCase("/api/auth/me")]
    [TestCase("/api/auth/sessions")]
    [TestCase("/api/authoring/templates")]
    public async Task Get_ActiveSession_DoesNotReturnUnauthorized(string url)
    {
        // Arrange
        var user = await UserTestData.AddAsync(Factory, "mfa-active@example.com", "Password123!");
        var issued = await SessionTestData.CreateAsync(Factory, user.Id, AuthLevel.Active);
        Client.DefaultRequestHeaders.Add("Cookie", $"{SessionCookie.Name}={issued.RawToken}");

        // Act
        var response = await Client.GetAsync(url);

        // Assert
        Assert.That(response.StatusCode, Is.Not.EqualTo(HttpStatusCode.Unauthorized));
    }

    [Test]
    public async Task Post_AdministratorWithMfaPendingSession_ReturnsUnauthorizedOnAdminRoute()
    {
        // Arrange
        var admin = await UserTestData.AddAsync(
            Factory, "mfa-pending-admin@example.com", "Password123!", role: AccountRole.Administrator);
        var issued = await SessionTestData.CreateAsync(Factory, admin.Id, AuthLevel.MfaPending);
        Client.DefaultRequestHeaders.Add("Cookie", $"{SessionCookie.Name}={issued.RawToken}");

        // Act
        var response = await Client.PostAsync($"/api/admin/accounts/{Guid.NewGuid()}/unlock", null);

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [Test]
    public async Task Post_AdministratorWithActiveSession_DoesNotReturnUnauthorizedOnAdminRoute()
    {
        // Arrange
        var admin = await UserTestData.AddAsync(
            Factory, "mfa-active-admin@example.com", "Password123!", role: AccountRole.Administrator);
        await MfaTestData.AddEnabledAsync(Factory, admin.Id, "JBSWY3DPEHPK3PXP");
        var issued = await SessionTestData.CreateAsync(Factory, admin.Id, AuthLevel.Active);
        Client.DefaultRequestHeaders.Add("Cookie", $"{SessionCookie.Name}={issued.RawToken}");

        // Act
        var response = await Client.PostAsync($"/api/admin/accounts/{Guid.NewGuid()}/unlock", null);

        // Assert
        Assert.That(response.StatusCode, Is.Not.EqualTo(HttpStatusCode.Unauthorized));
    }
}
