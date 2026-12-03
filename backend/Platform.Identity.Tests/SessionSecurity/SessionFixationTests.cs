using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Platform.Api.Modules.SessionSecurity.Rotation;
using Platform.Audit.Contracts;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Models.Sessions;
using Platform.Identity.Services.Sessions;
using Platform.Identity.Tests.Helpers;
using Platform.Identity.Tests.Integration;
using Platform.SessionSecurity.Domain;

// IDN-11 TIM 09
namespace Platform.Identity.Tests.SessionSecurity;

/// <summary>
/// IDN-11 against a real PostgreSQL database: a cookie from before a login or a privilege
/// change is rejected everywhere, including after logout and account blocking, and the
/// audited rotation never carries a token, a hash or a session handle (AUD-03).
/// </summary>
[TestFixture]
[NonParallelizable]
[Category("IDN-11")]
public class SessionFixationTests : IntegrationTestBase
{
    private const string Password = "Password123!";
    private const string PlantedToken = "attacker-planted-session-token";

    [OneTimeSetUp]
    public async Task MigrateAuditSchema() =>
        await Platform.Audit.Composition.AuditPersistenceExtensions.MigrateAuditDatabaseAsync(
            TestDatabaseFixture.ConnectionString);

    [Test]
    public async Task Login_WithPlantedCookieFromBeforeLogin_ShouldRejectThePlantedToken()
    {
        // Arrange
        var user = await UserTestData.AddAsync(Factory, "victim-a@example.com", Password);
        using var plantedRequest = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login")
        {
            Content = JsonContent.Create(new { Email = user.Email, Password })
        };
        plantedRequest.Headers.Add("Cookie", $"{SessionCookie.Name}={PlantedToken}");

        // Act
        var login = await Client.SendAsync(plantedRequest);
        var afterLogin = await SendWithCookieAsync(HttpMethod.Get, "/api/auth/me", PlantedToken);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(login.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(afterLogin.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        });
    }

    [Test]
    public async Task Login_WhenUserLogsInTwice_ShouldRejectThePreviousCookieAndAcceptTheNewOne()
    {
        // Arrange
        var user = await UserTestData.AddAsync(Factory, "victim-b@example.com", Password);

        // Act
        var firstLogin = await Client.PostAsJsonAsync(
            "/api/auth/login", new { Email = user.Email, Password });
        var firstToken = SessionCookieValue(firstLogin);

        var secondLogin = await Client.PostAsJsonAsync(
            "/api/auth/login", new { Email = user.Email, Password });
        var secondToken = SessionCookieValue(secondLogin);

        var firstStillWorks = await SendWithCookieAsync(HttpMethod.Get, "/api/auth/me", firstToken);
        var secondStillWorks = await SendWithCookieAsync(HttpMethod.Get, "/api/auth/me", secondToken);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(firstToken, Is.Not.EqualTo(secondToken));
            Assert.That(firstStillWorks.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(secondStillWorks.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        });
    }

    [Test]
    public async Task RotateCurrentSession_AfterPrivilegeChange_ShouldRejectTheOldCookieAndAcceptTheNewOne()
    {
        // Arrange
        var user = await UserTestData.AddAsync(Factory, "victim-c@example.com", Password);
        var (oldToken, oldSession) = await SessionTestData.CreateAsync(Factory, user.Id, AuthLevel.MfaPending);

        using var scope = Factory.Services.CreateScope();
        var httpContext = AuthenticatedHttpContext(
            scope, oldToken, user.Id, oldSession.SessionHandle, AuthLevel.MfaPending);
        var rotation = scope.ServiceProvider.GetRequiredService<ISessionPrivilegeChangeRotation>();

        // Act
        var result = await rotation.RotateCurrentSessionAsync(
            httpContext, RotationTrigger.MfaCompleted, SessionPrivilegeLevel.Authenticated);
        var newToken = SetCookieValue(httpContext, SessionCookie.Name);

        var oldStillWorks = await SendWithCookieAsync(HttpMethod.Get, "/api/auth/me", oldToken);
        var newWorks = await SendWithCookieAsync(HttpMethod.Get, "/api/auth/me", newToken);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(result.Rotated, Is.True);
            Assert.That(newToken, Is.Not.EqualTo(oldToken));
            Assert.That(oldStillWorks.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(newWorks.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        });
    }

    [Test]
    public async Task RotateCurrentSession_ThenAccountIsBlocked_ShouldRejectNoCookieOfTheChain()
    {
        // Arrange: AdminId must be one of Stub:AdminIds of appsettings.Development.json, as in
        // Integration/Accounts/AccountStatusChangeIntegrationTests.
        var adminId = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var admin = await UserTestData.AddAdministratorAsync(Factory, adminId, "admin-a@example.com");
        var adminSession = await SessionTestData.CreateAsync(Factory, admin.Id);
        var user = await UserTestData.AddAsync(Factory, "victim-d@example.com", Password);
        var (oldToken, oldSession) = await SessionTestData.CreateAsync(Factory, user.Id, AuthLevel.MfaPending);

        using var scope = Factory.Services.CreateScope();
        var httpContext = AuthenticatedHttpContext(
            scope, oldToken, user.Id, oldSession.SessionHandle, AuthLevel.MfaPending);
        var rotation = scope.ServiceProvider.GetRequiredService<ISessionPrivilegeChangeRotation>();
        await rotation.RotateCurrentSessionAsync(
            httpContext, RotationTrigger.MfaCompleted, SessionPrivilegeLevel.Authenticated);
        var newToken = SetCookieValue(httpContext, SessionCookie.Name);

        // Act
        var block = await SendWithCookieAsync(
            HttpMethod.Put, $"/api/admin/accounts/{user.Id}/status", adminSession.RawToken, new { status = "BLOCKED" });
        var oldAfterBlock = await SendWithCookieAsync(HttpMethod.Get, "/api/auth/me", oldToken);
        var newAfterBlock = await SendWithCookieAsync(HttpMethod.Get, "/api/auth/me", newToken);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(block.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(oldAfterBlock.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(newAfterBlock.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        });
    }

    [Test]
    public async Task RotateCurrentSession_ThenLogoutOnTheNewCookie_ShouldRejectTheNewCookieAfterwards()
    {
        // Arrange
        var user = await UserTestData.AddAsync(Factory, "victim-e@example.com", Password);
        var (oldToken, oldSession) = await SessionTestData.CreateAsync(Factory, user.Id, AuthLevel.MfaPending);

        using var scope = Factory.Services.CreateScope();
        var httpContext = AuthenticatedHttpContext(
            scope, oldToken, user.Id, oldSession.SessionHandle, AuthLevel.MfaPending);
        var rotation = scope.ServiceProvider.GetRequiredService<ISessionPrivilegeChangeRotation>();
        await rotation.RotateCurrentSessionAsync(
            httpContext, RotationTrigger.MfaCompleted, SessionPrivilegeLevel.Authenticated);
        var newToken = SetCookieValue(httpContext, SessionCookie.Name);

        // Act
        var logout = await SendWithCookieAsync(HttpMethod.Post, "/api/auth/logout", newToken);
        var newAfterLogout = await SendWithCookieAsync(HttpMethod.Get, "/api/auth/me", newToken);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(logout.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
            Assert.That(newAfterLogout.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        });
    }

    [Test]
    public async Task RotateCurrentSession_WithAbsoluteExpiryOfTheOldSession_ShouldKeepItOnTheNewSession()
    {
        // Arrange
        var user = await UserTestData.AddAsync(Factory, "victim-f@example.com", Password);
        var lifetime = TimeSpan.FromHours(3);
        var (oldToken, oldSession) = await SessionTestData.CreateAsync(
            Factory, user.Id, AuthLevel.MfaPending, lifetime);

        using var scope = Factory.Services.CreateScope();
        var httpContext = AuthenticatedHttpContext(
            scope, oldToken, user.Id, oldSession.SessionHandle, AuthLevel.MfaPending);
        var rotation = scope.ServiceProvider.GetRequiredService<ISessionPrivilegeChangeRotation>();

        // Act
        await rotation.RotateCurrentSessionAsync(
            httpContext, RotationTrigger.MfaCompleted, SessionPrivilegeLevel.Authenticated);
        var newToken = SetCookieValue(httpContext, SessionCookie.Name);
        var newSession = await SessionTestData.FindByTokenAsync(Factory, newToken);

        // Assert
        Assert.That(newSession!.ExpiresAt, Is.EqualTo(oldSession.ExpiresAt).Within(TimeSpan.FromSeconds(1)));
    }

    [Test]
    public async Task RotateCurrentSession_WritesAnAuditRecord_ShouldNotContainAnyTokenOrHandle()
    {
        // Arrange
        var user = await UserTestData.AddAsync(Factory, "victim-g@example.com", Password);
        var (oldToken, oldSession) = await SessionTestData.CreateAsync(Factory, user.Id, AuthLevel.MfaPending);

        using var scope = Factory.Services.CreateScope();
        var httpContext = AuthenticatedHttpContext(
            scope, oldToken, user.Id, oldSession.SessionHandle, AuthLevel.MfaPending);
        var rotation = scope.ServiceProvider.GetRequiredService<ISessionPrivilegeChangeRotation>();

        // Act
        var result = await rotation.RotateCurrentSessionAsync(
            httpContext, RotationTrigger.MfaCompleted, SessionPrivilegeLevel.Authenticated);
        var newToken = SetCookieValue(httpContext, SessionCookie.Name);
        var record = (await AuditTestData.RowsAsync(user.Id, AuditEventTypes.SessionRotated)).Single();

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(result.Rotated, Is.True);
            Assert.That(record.Raw, Does.Not.Contain(oldToken));
            Assert.That(record.Raw, Does.Not.Contain(newToken));
            Assert.That(record.Raw, Does.Not.Contain(oldSession.SessionHandle.ToString()));
        });
    }

    /// <summary>
    /// Builds the <see cref="HttpContext"/> a controller would pass to <see cref="ISessionPrivilegeChangeRotation"/>:
    /// the request carries the cookie of the session being rotated, and <see cref="SessionIdentityContext"/> (read
    /// through <see cref="IHttpContextAccessor"/>) sees the same validated session SessionCheckMiddleware would
    /// have put there. There is no HTTP endpoint that calls this hook yet (D7 covers login; MFA replaces the
    /// session itself, see ISessionPrivilegeChangeRotation's remarks), so the test calls it directly.
    /// </summary>
    private static HttpContext AuthenticatedHttpContext(
        IServiceScope scope, string token, Guid userId, Guid sessionHandle, AuthLevel level)
    {
        var httpContext = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        httpContext.Request.Headers.Append("Cookie", $"{SessionCookie.Name}={token}");
        httpContext.Items[SessionHttpContextItems.Session] = new ValidateSession(sessionHandle, userId, level);

        scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>().HttpContext = httpContext;
        return httpContext;
    }

    private static string SetCookieValue(HttpContext httpContext, string name) =>
        Microsoft.Net.Http.Headers.SetCookieHeaderValue
            .ParseList(httpContext.Response.Headers.SetCookie!)
            .Single(cookie => cookie.Name == name)
            .Value.ToString();

    private static string? SessionCookieValue(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out var values)
            ? values
                .Select(value => Microsoft.Net.Http.Headers.SetCookieHeaderValue.Parse(value))
                .SingleOrDefault(cookie => cookie.Name == SessionCookie.Name)?.Value.ToString()
            : null;

    private static async Task<HttpResponseMessage> SendWithCookieAsync(
        HttpMethod method, string url, string? token, object? body = null)
    {
        using var request = new HttpRequestMessage(method, url);
        if (!string.IsNullOrEmpty(token))
            request.Headers.Add("Cookie", $"{SessionCookie.Name}={token}");
        if (body is not null)
            request.Content = JsonContent.Create(body);
        return await Client.SendAsync(request);
    }
}
