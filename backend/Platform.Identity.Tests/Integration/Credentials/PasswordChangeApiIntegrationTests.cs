using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Services.Csrf;
using Platform.Identity.Services.Sessions;
using Platform.Identity.Tests.Helpers;
using Platform.Identity.Testing;

namespace Platform.Identity.Tests.Integration.Credentials;

[TestFixture]
[NonParallelizable]
[Category("IDN-04")]
public sealed class PasswordChangeApiIntegrationTests
    : IntegrationTestBase
{
    private const string ChangeUrl =
        "/api/auth/password-change";

    private const string MeUrl =
        "/api/auth/me";

    private const string CurrentPassword =
        "CurrentPassword123!";

    private const string NewPassword =
        "NewPassword456!";

    private const string WrongPassword =
        "WrongPassword789!";

    private const int RateLimitPermitCount = 10;

    private const int RateLimitWindowSeconds = 900;

    [Test]
    public async Task ChangePassword_WithoutSession_ShouldReturn401()
    {
        // Arrange
        using HttpClient http =
            Factory.CreateDefaultClient();

        using HttpRequestMessage request =
            ChangeRequest(CurrentPassword, NewPassword);

        // Act
        using HttpResponseMessage response =
            await http.SendAsync(request);

        // Assert
        Assert.That(
            response.StatusCode,
            Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [Test]
    public async Task ChangePassword_WithoutCsrfToken_ShouldReturn403_AndKeepPassword()
    {
        // Arrange
        UserAccount account = await CreateAccountAsync();

        (string rawToken, Session session) =
            await SessionTestData.CreateAsync(
                Factory,
                account.Id);

        using HttpClient http =
            Factory.CreateDefaultClient();

        using HttpRequestMessage request =
            ChangeRequest(CurrentPassword, NewPassword);

        request.Headers.Add(
            "Cookie",
            $"{SessionCookie.Name}={rawToken}");

        // Act
        using HttpResponseMessage response =
            await http.SendAsync(request);

        // Assert
        Assert.That(
            response.StatusCode,
            Is.EqualTo(HttpStatusCode.Forbidden));

        Assert.That(
            await ReadCodeAsync(response),
            Is.EqualTo(CsrfToken.InvalidCode));

        await AssertPasswordUnchangedAsync(account);

        Assert.That(
            await MeStatusAsync(http, rawToken),
            Is.EqualTo(HttpStatusCode.OK));
    }

    [Test]
    public async Task ChangePassword_MfaPendingSession_ShouldReturn401_AndKeepPassword()
    {
        // Arrange
        UserAccount account = await CreateAccountAsync();

        (string rawToken, Session session) =
            await SessionTestData.CreateAsync(
                Factory,
                account.Id,
                AuthLevel.MfaPending);

        using HttpClient http =
            Factory.CreateDefaultClient();

        CsrfPair pair =
            await CsrfPair.FetchAsync(http, rawToken);

        using HttpRequestMessage request =
            ChangeRequest(CurrentPassword, NewPassword);

        pair.ApplyTo(request, rawToken);

        // Act
        using HttpResponseMessage response =
            await http.SendAsync(request);

        // Assert
        Assert.That(
            response.StatusCode,
            Is.EqualTo(HttpStatusCode.Unauthorized));

        await AssertPasswordUnchangedAsync(account);
    }

    [Test]
    public async Task ChangePassword_RevokedSession_ShouldReturn401_AndKeepPassword()
    {
        // Arrange
        UserAccount account = await CreateAccountAsync();

        (string rawToken, Session session) =
            await SessionTestData.CreateAsync(
                Factory,
                account.Id);

        using HttpClient http =
            Factory.CreateDefaultClient();

        CsrfPair pair =
            await CsrfPair.FetchAsync(http, rawToken);

        await SessionTestData.RevokeAsync(session.Id);

        using HttpRequestMessage request =
            ChangeRequest(CurrentPassword, NewPassword);

        pair.ApplyTo(request, rawToken);

        // Act
        using HttpResponseMessage response =
            await http.SendAsync(request);

        // Assert
        Assert.That(
            response.StatusCode,
            Is.EqualTo(HttpStatusCode.Unauthorized));

        await AssertPasswordUnchangedAsync(account);
    }

    [TestCase(AccountStatus.Blocked)]
    [TestCase(AccountStatus.Archived)]
    public async Task ChangePassword_InactiveAccount_ShouldReturn401_AndKeepPassword(
        AccountStatus status)
    {
        // Arrange
        UserAccount account = await CreateAccountAsync();

        (string rawToken, Session session) =
            await SessionTestData.CreateAsync(
                Factory,
                account.Id);

        using HttpClient http =
            Factory.CreateDefaultClient();

        CsrfPair pair =
            await CsrfPair.FetchAsync(http, rawToken);

        await UserTestData.SetStatusAsync(
            Factory,
            account.Id,
            status);

        using HttpRequestMessage request =
            ChangeRequest(CurrentPassword, NewPassword);

        pair.ApplyTo(request, rawToken);

        // Act
        using HttpResponseMessage response =
            await http.SendAsync(request);

        // Assert
        Assert.That(
            response.StatusCode,
            Is.EqualTo(HttpStatusCode.Unauthorized));

        await AssertPasswordUnchangedAsync(account);
    }

    [Test]
    public async Task ChangePassword_WrongCurrentPassword_ShouldReturn401_AndKeepSession()
    {
        // Arrange
        UserAccount account = await CreateAccountAsync();

        (string rawToken, Session session) =
            await SessionTestData.CreateAsync(
                Factory,
                account.Id);

        using HttpClient http =
            Factory.CreateDefaultClient();

        CsrfPair pair =
            await CsrfPair.FetchAsync(http, rawToken);

        using HttpRequestMessage request =
            ChangeRequest(WrongPassword, NewPassword);

        pair.ApplyTo(request, rawToken);

        // Act
        using HttpResponseMessage response =
            await http.SendAsync(request);

        // Assert
        Assert.That(
            response.StatusCode,
            Is.EqualTo(HttpStatusCode.Unauthorized));

        Assert.That(
            await ReadCodeAsync(response),
            Is.EqualTo("invalid_current_password"));

        await AssertPasswordUnchangedAsync(account);

        Assert.That(
            await MeStatusAsync(http, rawToken),
            Is.EqualTo(HttpStatusCode.OK));
    }

    [Test]
    public async Task ChangePassword_InvalidNewPassword_ShouldReturn400_AndKeepSession()
    {
        // Arrange
        UserAccount account = await CreateAccountAsync();

        (string rawToken, Session session) =
            await SessionTestData.CreateAsync(
                Factory,
                account.Id);

        using HttpClient http =
            Factory.CreateDefaultClient();

        CsrfPair pair =
            await CsrfPair.FetchAsync(http, rawToken);

        using HttpRequestMessage request =
            ChangeRequest(CurrentPassword, "weak");

        pair.ApplyTo(request, rawToken);

        // Act
        using HttpResponseMessage response =
            await http.SendAsync(request);

        // Assert
        Assert.That(
            response.StatusCode,
            Is.EqualTo(HttpStatusCode.BadRequest));

        Assert.That(
            await ReadCodeAsync(response),
            Is.EqualTo("invalid_new_password"));

        await AssertPasswordUnchangedAsync(account);

        Assert.That(
            await MeStatusAsync(http, rawToken),
            Is.EqualTo(HttpStatusCode.OK));
    }

    [Test]
    public async Task ChangePassword_ValidRequest_ShouldReturn204_AndRevokeSessions()
    {
        // Arrange
        UserAccount account = await CreateAccountAsync();
        UserAccount otherAccount = await CreateAccountAsync();

        (string rawToken, Session session) =
            await SessionTestData.CreateAsync(
                Factory,
                account.Id);

        (string secondToken, Session secondSession) =
            await SessionTestData.CreateAsync(
                Factory,
                account.Id);

        (string otherToken, Session otherSession) =
            await SessionTestData.CreateAsync(
                Factory,
                otherAccount.Id);

        using HttpClient http =
            Factory.CreateDefaultClient();

        CsrfPair pair =
            await CsrfPair.FetchAsync(http, rawToken);

        using HttpRequestMessage request =
            ChangeRequest(CurrentPassword, NewPassword);

        pair.ApplyTo(request, rawToken);

        // Act
        using HttpResponseMessage response =
            await http.SendAsync(request);

        // Assert
        Assert.That(
            response.StatusCode,
            Is.EqualTo(HttpStatusCode.NoContent));

        Assert.That(
            response.Headers.CacheControl?.NoStore,
            Is.True);

        Assert.That(
            await response.Content.ReadAsStringAsync(),
            Is.Empty);

        AssertCookieCleared(response, SessionCookie.Name);
        AssertCookieCleared(response, CsrfToken.CookieName);
        AssertCookieCleared(response, CsrfToken.ReadableCookieName);

        if (await UserTestData.GetAsync(
                Factory,
                account.Id) is UserAccount updated)
        {
            Assert.That(
                updated.PasswordHash,
                Is.Not.EqualTo(account.PasswordHash));
        }
        else
        {
            Assert.Fail("Updated account was not found.");
        }

        Assert.That(
            await MeStatusAsync(http, rawToken),
            Is.EqualTo(HttpStatusCode.Unauthorized));

        Assert.That(
            await MeStatusAsync(http, secondToken),
            Is.EqualTo(HttpStatusCode.Unauthorized));

        Assert.That(
            await MeStatusAsync(http, otherToken),
            Is.EqualTo(HttpStatusCode.OK));

        await AssertPasswordUnchangedAsync(otherAccount);
    }

    [Test]
    public async Task ChangePassword_InjectedUserId_ShouldChangeOnlyAuthenticatedAccount()
    {
        // Arrange
        UserAccount caller = await CreateAccountAsync();
        UserAccount target = await CreateAccountAsync();

        (string rawToken, Session session) =
            await SessionTestData.CreateAsync(
                Factory,
                caller.Id);

        using HttpClient http =
            Factory.CreateDefaultClient();

        CsrfPair pair =
            await CsrfPair.FetchAsync(http, rawToken);

        using HttpRequestMessage request =
            new(HttpMethod.Post, ChangeUrl)
            {
                Content = JsonContent.Create(new
                {
                    userId = target.Id,
                    currentPassword = CurrentPassword,
                    newPassword = NewPassword
                })
            };

        pair.ApplyTo(request, rawToken);

        // Act
        using HttpResponseMessage response =
            await http.SendAsync(request);

        // Assert
        Assert.That(
            response.StatusCode,
            Is.EqualTo(HttpStatusCode.NoContent));

        await AssertPasswordUnchangedAsync(target);

        if (await UserTestData.GetAsync(
                Factory,
                caller.Id) is UserAccount updated)
        {
            Assert.That(
                updated.PasswordHash,
                Is.Not.EqualTo(caller.PasswordHash));
        }
        else
        {
            Assert.Fail("Caller account was not found.");
        }
    }

    [Test]
    public async Task ChangePassword_AboveRateLimit_ShouldReturn429_AndKeepPassword()
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        (string rawToken, Session session) =
            await SessionTestData.CreateAsync(
                Factory,
                account.Id);

        using WebApplicationFactory<Program> host =
            Factory.WithWebHostBuilder(builder =>
            {
                builder.UseSetting(
                    "RateLimiting:PasswordChange:PermitLimit",
                    RateLimitPermitCount.ToString(
                        System.Globalization.CultureInfo.InvariantCulture));

                builder.UseSetting(
                    "RateLimiting:PasswordChange:WindowSeconds",
                    RateLimitWindowSeconds.ToString(
                        System.Globalization.CultureInfo.InvariantCulture));
            });

        using HttpClient http =
            host.CreateDefaultClient();

        CsrfPair pair =
            await CsrfPair.FetchAsync(http, rawToken);

        for (int attempt = 0;
             attempt < RateLimitPermitCount;
             attempt++)
        {
            using HttpRequestMessage request =
                ChangeRequest(WrongPassword, NewPassword);

            pair.ApplyTo(request, rawToken);

            using HttpResponseMessage response =
                await http.SendAsync(request);

            Assert.That(
                response.StatusCode,
                Is.EqualTo(HttpStatusCode.Unauthorized),
                $"Attempt {attempt + 1} should reach password verification.");

            Assert.That(
                await ReadCodeAsync(response),
                Is.EqualTo("invalid_current_password"));
        }

        using HttpRequestMessage blocked =
            ChangeRequest(CurrentPassword, NewPassword);

        pair.ApplyTo(blocked, rawToken);

        // Act
        using HttpResponseMessage result =
            await http.SendAsync(blocked);

        // Assert
        Assert.That(
            result.StatusCode,
            Is.EqualTo(HttpStatusCode.TooManyRequests));

        Assert.That(
            await ReadCodeAsync(result),
            Is.EqualTo("rate_limited"));

        Assert.That(
            result.Headers.RetryAfter,
            Is.Not.Null);

        Assert.That(
            result.Headers.CacheControl?.NoStore,
            Is.True);

        if (result.Headers.RetryAfter?.Delta is TimeSpan retryAfter)
        {
            Assert.That(
                retryAfter.TotalSeconds,
                Is.InRange(1, RateLimitWindowSeconds));
        }
        else
        {
            Assert.Fail("Retry-After must contain a delay in seconds.");
        }

        await AssertPasswordUnchangedAsync(account);

        Assert.That(
            await MeStatusAsync(http, rawToken),
            Is.EqualTo(HttpStatusCode.OK));
    }
    [Test]
    public async Task ChangePassword_AccountLimitAcrossSessions_ShouldReturn429AndPreserveOtherAccount()
    {
        // Arrange
        UserAccount account = await CreateAccountAsync();
        UserAccount otherAccount = await CreateAccountAsync();

        (string firstToken, Session firstSession) =
            await SessionTestData.CreateAsync(
                Factory,
                account.Id);

        (string secondToken, Session secondSession) =
            await SessionTestData.CreateAsync(
                Factory,
                account.Id);

        (string otherToken, Session otherSession) =
            await SessionTestData.CreateAsync(
                Factory,
                otherAccount.Id);

        using WebApplicationFactory<Program> host =
            Factory.WithWebHostBuilder(builder =>
            {
                builder.UseSetting(
                    "RateLimiting:PasswordChange:PermitLimit",
                    "100");

                builder.UseSetting(
                    "RateLimiting:PasswordChange:WindowSeconds",
                    "900");

                builder.UseSetting(
                    "RateLimiting:PasswordChangePerAccount:PermitLimit",
                    "3");

                builder.UseSetting(
                    "RateLimiting:PasswordChangePerAccount:WindowSeconds",
                    "900");
            });

        using HttpClient http =
            host.CreateDefaultClient();

        CsrfPair firstPair =
            await CsrfPair.FetchAsync(http, firstToken);

        CsrfPair secondPair =
            await CsrfPair.FetchAsync(http, secondToken);

        CsrfPair otherPair =
            await CsrfPair.FetchAsync(http, otherToken);

        for (int attempt = 0; attempt < 3; attempt++)
        {
            using HttpRequestMessage request =
                ChangeRequest(WrongPassword, NewPassword);

            firstPair.ApplyTo(request, firstToken);

            using HttpResponseMessage response =
                await http.SendAsync(request);

            Assert.That(
                response.StatusCode,
                Is.EqualTo(HttpStatusCode.Unauthorized));

            Assert.That(
                await ReadCodeAsync(response),
                Is.EqualTo("invalid_current_password"));
        }

        using HttpRequestMessage blocked =
            ChangeRequest(CurrentPassword, NewPassword);

        secondPair.ApplyTo(blocked, secondToken);

        // Act
        using HttpResponseMessage result =
            await http.SendAsync(blocked);

        using HttpRequestMessage otherRequest =
            ChangeRequest(WrongPassword, NewPassword);

        otherPair.ApplyTo(otherRequest, otherToken);

        using HttpResponseMessage otherResult =
            await http.SendAsync(otherRequest);

        // Assert
        Assert.That(
            result.StatusCode,
            Is.EqualTo(HttpStatusCode.TooManyRequests));

        Assert.That(
            await ReadCodeAsync(result),
            Is.EqualTo("rate_limited"));

        Assert.That(
            result.Headers.CacheControl?.NoStore,
            Is.True);

        Assert.That(
            result.Headers.RetryAfter?.Delta?.TotalSeconds,
            Is.InRange(1, 900));

        Assert.That(
            result.Headers.Contains("X-Correlation-ID"),
            Is.True);

        Assert.That(
            otherResult.StatusCode,
            Is.EqualTo(HttpStatusCode.Unauthorized));

        Assert.That(
            await ReadCodeAsync(otherResult),
            Is.EqualTo("invalid_current_password"));

        await AssertPasswordUnchangedAsync(account);
        await AssertPasswordUnchangedAsync(otherAccount);

        Assert.That(
            await MeStatusAsync(http, firstToken),
            Is.EqualTo(HttpStatusCode.OK));

        Assert.That(
            await MeStatusAsync(http, secondToken),
            Is.EqualTo(HttpStatusCode.OK));

        Assert.That(
            await MeStatusAsync(http, otherToken),
            Is.EqualTo(HttpStatusCode.OK));
    }

    private static Task<UserAccount> CreateAccountAsync() =>
        UserTestData.AddAsync(
            Factory,
            $"password-change-{Guid.NewGuid():N}@example.test",
            CurrentPassword);

    private static HttpRequestMessage ChangeRequest(
        string currentPassword,
        string newPassword) =>
        new(HttpMethod.Post, ChangeUrl)
        {
            Content = JsonContent.Create(new
            {
                currentPassword,
                newPassword
            })
        };

    private static async Task AssertPasswordUnchangedAsync(
        UserAccount original)
    {
        if (await UserTestData.GetAsync(
                Factory,
                original.Id) is UserAccount stored)
        {
            Assert.That(
                stored.PasswordHash,
                Is.EqualTo(original.PasswordHash));
        }
        else
        {
            Assert.Fail("Expected account was not found.");
        }
    }

    private static async Task<HttpStatusCode> MeStatusAsync(
        HttpClient http,
        string rawToken)
    {
        using HttpRequestMessage request =
            new(HttpMethod.Get, MeUrl);

        request.Headers.Add(
            "Cookie",
            $"{SessionCookie.Name}={rawToken}");

        using HttpResponseMessage response =
            await http.SendAsync(request);

        return response.StatusCode;
    }

    private static async Task<string> ReadCodeAsync(
        HttpResponseMessage response)
    {
        using JsonDocument document =
            JsonDocument.Parse(
                await response.Content.ReadAsStringAsync());

        return document.RootElement
            .GetProperty("code")
            .GetString() ?? string.Empty;
    }

    private static void AssertCookieCleared(
        HttpResponseMessage response,
        string cookieName)
    {
        bool cleared =
            response.Headers.TryGetValues(
                "Set-Cookie",
                out IEnumerable<string>? cookies) &&
            cookies is { } &&
            cookies.Any(cookie =>
                cookie.StartsWith(
                    cookieName + "=;",
                    StringComparison.Ordinal) &&
                cookie.Contains(
                    "1970",
                    StringComparison.Ordinal));

        Assert.That(
            cleared,
            Is.True,
            $"Expected cookie {cookieName} to be cleared.");
    }
}