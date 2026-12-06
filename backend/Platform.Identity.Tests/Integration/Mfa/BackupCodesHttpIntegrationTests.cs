using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Helpers.Mfa;
using Platform.Identity.Models.Sessions;
using Platform.Identity.Services.Csrf;
using Platform.Identity.Services.Sessions;
using Platform.Identity.Testing;
using Platform.Identity.Tests.Helpers;

namespace Platform.Identity.Tests.Integration.Mfa;

[TestFixture]
[Category("IDN-09")]
[NonParallelizable]
public sealed class BackupCodesHttpIntegrationTests
    : MfaIntegrationTestBase
{
    private const string GenerateUrl =
        "/api/auth/mfa/backup-codes/generate";

    private const string VerifyUrl =
        "/api/auth/mfa/backup-codes/verify";

    private const string WrongPassword =
        "IncorrectPassword123!";

    private const string InvalidCode =
        "01234567-89ABCDEF-01234567-89ABCDEF";

    [Test]
    public async Task Generate_ValidPassword_ReturnsCodesAndRotatesSession()
    {
        // Arrange
        Guid userId = await CreateAccountAsync();

        (string rawToken, _) =
            await SessionTestData.CreateAsync(
                Factory,
                userId,
                AuthLevel.Active);

        if (await SessionTestData.FindByTokenAsync(
                Factory,
                rawToken) is not Session originalSession)
        {
            Assert.Fail("Original session was not persisted.");
            return;
        }

        using HttpClient browser = CreateBrowser();

        CsrfPair pair =
            await CsrfPair.FetchAsync(browser, rawToken);

        // Act
        using HttpResponseMessage response =
            await SendAsync(
                browser,
                GenerateUrl,
                rawToken,
                pair,
                new { CurrentPassword = Password });

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        AssertNoStore(response);

        string[] codes = await ReadCodesAsync(response);

        Assert.That(codes, Has.Length.EqualTo(10));
        Assert.That(codes.Distinct().Count(), Is.EqualTo(10));

        foreach (string code in codes)
        {
            Assert.That(
                code,
                Does.Match("^[0-9A-F]{8}(-[0-9A-F]{8}){3}$"));
        }

        string rotatedToken =
            ReadCookie(response, SessionCookie.Name);

        Assert.That(rotatedToken, Is.Not.Empty);
        Assert.That(rotatedToken, Is.Not.EqualTo(rawToken));

        Assert.That(
            await response.Content.ReadAsStringAsync(),
            Does.Not.Contain(rotatedToken));

        Assert.That(
            await MeStatusAsync(browser, rawToken),
            Is.EqualTo(HttpStatusCode.Unauthorized));

        Assert.That(
            await MeStatusAsync(browser, rotatedToken),
            Is.EqualTo(HttpStatusCode.OK));

        if (await SessionTestData.FindByTokenAsync(
                Factory,
                rotatedToken) is Session rotated)
        {
            Assert.That(rotated.UserId, Is.EqualTo(userId));
            Assert.That(rotated.AuthLevel, Is.EqualTo(AuthLevel.Active));
            Assert.That(
                rotated.ExpiresAt,
                Is.EqualTo(originalSession.ExpiresAt));
        }
        else
        {
            Assert.Fail("Rotated session was not persisted.");
        }
    }

    [Test]
    public async Task Generate_Regeneration_RevokesPreviousCodesAndRefreshesCsrf()
    {
        // Arrange
        Guid userId = await CreateAccountAsync();

        (string rawToken, Session session) =
            await SessionTestData.CreateAsync(
                Factory,
                userId,
                AuthLevel.Active);

        using HttpClient browser = CreateBrowser();

        CsrfPair originalPair =
            await CsrfPair.FetchAsync(browser, rawToken);

        using HttpResponseMessage first =
            await SendAsync(
                browser,
                GenerateUrl,
                rawToken,
                originalPair,
                new { CurrentPassword = Password });

        Assert.That(first.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        string[] firstCodes = await ReadCodesAsync(first);

        string rotatedToken =
            ReadCookie(first, SessionCookie.Name);

        CsrfPair rotatedPair = originalPair with
        {
            Token = ReadCookie(first, CsrfToken.ReadableCookieName)
        };

        // Act
        using HttpResponseMessage staleCsrf =
            await SendAsync(
                browser,
                GenerateUrl,
                rotatedToken,
                originalPair,
                new { CurrentPassword = Password });

        using HttpResponseMessage second =
            await SendAsync(
                browser,
                GenerateUrl,
                rotatedToken,
                rotatedPair,
                new { CurrentPassword = Password });

        // Assert
        Assert.That(
            staleCsrf.StatusCode,
            Is.EqualTo(HttpStatusCode.Forbidden));

        Assert.That(
            await staleCsrf.Content.ReadAsStringAsync(),
            Does.Contain(CsrfToken.InvalidCode));

        Assert.That(second.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        string[] secondCodes = await ReadCodesAsync(second);

        Assert.That(secondCodes, Has.Length.EqualTo(10));
        Assert.That(firstCodes.Intersect(secondCodes), Is.Empty);

        (string pendingToken, Session pendingSession) =
            await SessionTestData.CreateAsync(
                Factory,
                userId,
                AuthLevel.MfaPending);

        CsrfPair pendingPair =
            await CsrfPair.FetchAsync(browser, pendingToken);

        using HttpResponseMessage revokedCode =
            await SendAsync(
                browser,
                VerifyUrl,
                pendingToken,
                pendingPair,
                new { Code = firstCodes[0] });

        Assert.That(
            revokedCode.StatusCode,
            Is.EqualTo(HttpStatusCode.Unauthorized));

        using HttpResponseMessage currentCode =
            await SendAsync(
                browser,
                VerifyUrl,
                pendingToken,
                pendingPair,
                new { Code = secondCodes[0] });

        Assert.That(
            currentCode.StatusCode,
            Is.EqualTo(HttpStatusCode.OK));
    }

    [Test]
    public async Task Generate_WrongPassword_RejectsWithoutRotatingSession()
    {
        // Arrange
        Guid userId = await CreateAccountAsync();

        (string rawToken, _) =
            await SessionTestData.CreateAsync(
                Factory,
                userId,
                AuthLevel.Active);

        using HttpClient browser = CreateBrowser();

        CsrfPair pair =
            await CsrfPair.FetchAsync(browser, rawToken);

        // Act
        using HttpResponseMessage response =
            await SendAsync(
                browser,
                GenerateUrl,
                rawToken,
                pair,
                new { CurrentPassword = WrongPassword });

        // Assert
        Assert.That(
            response.StatusCode,
            Is.EqualTo(HttpStatusCode.Unauthorized));

        Assert.That(
            await response.Content.ReadAsStringAsync(),
            Does.Contain("invalid_mfa"));

        AssertNoStore(response);

        Assert.That(
            ReadCookie(response, SessionCookie.Name),
            Is.Empty);

        Assert.That(
            await MeStatusAsync(browser, rawToken),
            Is.EqualTo(HttpStatusCode.OK));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task Generate_InvalidRequest_ReturnsBadRequest(
        bool oversized)
    {
        // Arrange
        Guid userId = await CreateAccountAsync();

        (string rawToken, _) =
            await SessionTestData.CreateAsync(
                Factory,
                userId,
                AuthLevel.Active);

        using HttpClient browser = CreateBrowser();

        CsrfPair pair =
            await CsrfPair.FetchAsync(browser, rawToken);

        object body = oversized
            ? new { CurrentPassword = new string('A', 129) }
            : new { };

        // Act
        using HttpResponseMessage response =
            await SendAsync(
                browser,
                GenerateUrl,
                rawToken,
                pair,
                body);

        // Assert
        Assert.That(
            response.StatusCode,
            Is.EqualTo(HttpStatusCode.BadRequest));

        AssertNoStore(response);

        Assert.That(
            ReadCookie(response, SessionCookie.Name),
            Is.Empty);
    }

    [Test]
    public async Task Generate_MfaPendingSession_RejectsRequest()
    {
        // Arrange
        Guid userId = await CreateAccountAsync();

        (string rawToken, _) =
            await SessionTestData.CreateAsync(
                Factory,
                userId,
                AuthLevel.MfaPending);

        using HttpClient browser = CreateBrowser();

        CsrfPair pair =
            await CsrfPair.FetchAsync(browser, rawToken);

        // Act
        using HttpResponseMessage response =
            await SendAsync(
                browser,
                GenerateUrl,
                rawToken,
                pair,
                new { CurrentPassword = Password });

        // Assert
        Assert.That(
            response.StatusCode,
            Is.EqualTo(HttpStatusCode.Unauthorized));

        AssertNoStore(response);
    }

    [TestCase(GenerateUrl)]
    [TestCase(VerifyUrl)]
    public async Task Post_WithoutSession_ReturnsUnauthorized(string url)
    {
        // Arrange
        using HttpClient browser = CreateBrowser();

        // Act
        using HttpResponseMessage response =
            await browser.PostAsJsonAsync(
                url,
                new
                {
                    CurrentPassword = Password,
                    Code = InvalidCode
                });

        // Assert
        Assert.That(
            response.StatusCode,
            Is.EqualTo(HttpStatusCode.Unauthorized));

        AssertNoStore(response);
    }

    [TestCase(GenerateUrl, AuthLevel.Active)]
    [TestCase(VerifyUrl, AuthLevel.MfaPending)]
    public async Task Post_WithoutCsrfToken_ReturnsForbidden(
        string url,
        AuthLevel level)
    {
        // Arrange
        Guid userId = await CreateAccountAsync();

        (string rawToken, _) =
            await SessionTestData.CreateAsync(
                Factory,
                userId,
                level);

        using HttpClient browser = CreateBrowser();

        using HttpRequestMessage request =
            new(HttpMethod.Post, url)
            {
                Content = JsonContent.Create(new
                {
                    CurrentPassword = Password,
                    Code = InvalidCode
                })
            };

        request.Headers.Add(
            "Cookie",
            $"{SessionCookie.Name}={rawToken}");

        // Act
        using HttpResponseMessage response =
            await browser.SendAsync(request);

        // Assert
        Assert.That(
            response.StatusCode,
            Is.EqualTo(HttpStatusCode.Forbidden));

        Assert.That(
            await response.Content.ReadAsStringAsync(),
            Does.Contain(CsrfToken.InvalidCode));

        AssertNoStore(response);
    }

    [Test]
    public async Task Verify_ValidCode_PromotesSessionAndRejectsReplay()
    {
        // Arrange
        Guid userId = await CreateAccountAsync();

        using HttpClient browser = CreateBrowser();

        string[] codes =
            await GenerateCodesAsync(browser, userId);

        (string firstToken, Session firstSession) =
            await SessionTestData.CreateAsync(
                Factory,
                userId,
                AuthLevel.MfaPending);

        (string secondToken, _) =
            await SessionTestData.CreateAsync(
                Factory,
                userId,
                AuthLevel.MfaPending);

        CsrfPair firstPair =
            await CsrfPair.FetchAsync(browser, firstToken);

        CsrfPair secondPair =
            await CsrfPair.FetchAsync(browser, secondToken);

        // Act
        using HttpResponseMessage verified =
            await SendAsync(
                browser,
                VerifyUrl,
                firstToken,
                firstPair,
                new { Code = codes[0] });

        using HttpResponseMessage replay =
            await SendAsync(
                browser,
                VerifyUrl,
                secondToken,
                secondPair,
                new { Code = codes[0] });

        // Assert
        Assert.That(
            verified.StatusCode,
            Is.EqualTo(HttpStatusCode.OK));

        AssertNoStore(verified);

        Assert.That(
            replay.StatusCode,
            Is.EqualTo(HttpStatusCode.Unauthorized));

        AssertNoStore(replay);

        string activeToken =
            ReadCookie(verified, SessionCookie.Name);

        Assert.That(activeToken, Is.Not.Empty);
        Assert.That(activeToken, Is.Not.EqualTo(firstToken));

        Assert.That(
            await MeStatusAsync(browser, activeToken),
            Is.EqualTo(HttpStatusCode.OK));

        Assert.That(
            await MeStatusAsync(browser, firstToken),
            Is.EqualTo(HttpStatusCode.Unauthorized));

        Assert.That(
            await MeStatusAsync(browser, secondToken),
            Is.EqualTo(HttpStatusCode.Unauthorized));

        Assert.That(
            await verified.Content.ReadAsStringAsync(),
            Is.Empty);

        if (await SessionTestData.FindByTokenAsync(
                Factory,
                activeToken) is Session active)
        {
            Assert.That(active.AuthLevel, Is.EqualTo(AuthLevel.Active));
            Assert.That(active.UserId, Is.EqualTo(userId));

            Assert.That(
                active.SessionHandle,
                Is.Not.EqualTo(firstSession.SessionHandle));
        }
        else
        {
            Assert.Fail("Active session was not persisted.");
        }

        CsrfPair activePair = firstPair with
        {
            Token = ReadCookie(
                verified,
                CsrfToken.ReadableCookieName)
        };

        using HttpResponseMessage oldCsrf =
            await SendAsync(
                browser,
                GenerateUrl,
                activeToken,
                firstPair,
                new { CurrentPassword = Password });

        Assert.That(
            oldCsrf.StatusCode,
            Is.EqualTo(HttpStatusCode.Forbidden));

        using HttpResponseMessage newCsrf =
            await SendAsync(
                browser,
                GenerateUrl,
                activeToken,
                activePair,
                new { CurrentPassword = WrongPassword });

        Assert.That(
            newCsrf.StatusCode,
            Is.EqualTo(HttpStatusCode.Unauthorized));

        Assert.That(
            await newCsrf.Content.ReadAsStringAsync(),
            Does.Contain("invalid_mfa"));
    }

    [Test]
    public async Task Verify_ActiveSession_DoesNotConsumeBackupCode()
    {
        // Arrange
        Guid userId = await CreateAccountAsync();

        using HttpClient browser = CreateBrowser();

        string[] codes =
            await GenerateCodesAsync(browser, userId);

        (string activeToken, _) =
            await SessionTestData.CreateAsync(
                Factory,
                userId,
                AuthLevel.Active);

        (string pendingToken, _) =
            await SessionTestData.CreateAsync(
                Factory,
                userId,
                AuthLevel.MfaPending);

        CsrfPair activePair =
            await CsrfPair.FetchAsync(browser, activeToken);

        CsrfPair pendingPair =
            await CsrfPair.FetchAsync(browser, pendingToken);

        // Act
        using HttpResponseMessage rejected =
            await SendAsync(
                browser,
                VerifyUrl,
                activeToken,
                activePair,
                new { Code = codes[0] });

        using HttpResponseMessage accepted =
            await SendAsync(
                browser,
                VerifyUrl,
                pendingToken,
                pendingPair,
                new { Code = codes[0] });

        // Assert
        Assert.That(
            rejected.StatusCode,
            Is.EqualTo(HttpStatusCode.Unauthorized));

        Assert.That(
            accepted.StatusCode,
            Is.EqualTo(HttpStatusCode.OK));
    }

    [TestCase("BackupCodeGenerate")]
    [TestCase("BackupCodeGeneratePerAccount")]
    public async Task Generate_RateLimitExceeded_Returns429(
        string policy)
    {
        // Arrange
        Guid userId = await CreateAccountAsync();

        (string rawToken, _) =
            await SessionTestData.CreateAsync(
                Factory,
                userId,
                AuthLevel.Active);

        using WebApplicationFactory<Program> host =
            Factory.WithWebHostBuilder(builder =>
            {
                builder.UseSetting(
                    "RateLimiting:BackupCodeGenerate:PermitLimit",
                    "10");

                builder.UseSetting(
                    "RateLimiting:BackupCodeGeneratePerAccount:PermitLimit",
                    "10");

                builder.UseSetting(
                    $"RateLimiting:{policy}:PermitLimit",
                    "1");
            });

        using HttpClient browser =
            host.CreateClient(new WebApplicationFactoryClientOptions
            {
                HandleCookies = false
            });

        CsrfPair pair =
            await CsrfPair.FetchAsync(browser, rawToken);

        using HttpResponseMessage first =
            await SendAsync(
                browser,
                GenerateUrl,
                rawToken,
                pair,
                new { CurrentPassword = WrongPassword });

        Assert.That(
            first.StatusCode,
            Is.EqualTo(HttpStatusCode.Unauthorized));

        // Act
        using HttpResponseMessage blocked =
            await SendAsync(
                browser,
                GenerateUrl,
                rawToken,
                pair,
                new { CurrentPassword = Password });

        // Assert
        Assert.That(
            blocked.StatusCode,
            Is.EqualTo(HttpStatusCode.TooManyRequests));

        Assert.That(
            await blocked.Content.ReadAsStringAsync(),
            Does.Contain("rate_limited"));

        Assert.That(blocked.Headers.Contains("Retry-After"), Is.True);
        AssertNoStore(blocked);
    }

    private static async Task<Guid> CreateAccountAsync()
    {
        UserAccount account =
            await UserTestData.AddAsync(
                Factory,
                $"backup-http-{Guid.NewGuid():N}@example.com",
                Password);

        await MfaTestData.AddEnabledAsync(
            Factory,
            account.Id,
            TotpHelpers.GenerateSecret());

        return account.Id;
    }

    private static HttpClient CreateBrowser()
    {
        return Factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                HandleCookies = false
            });
    }

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient browser,
        string url,
        string rawToken,
        CsrfPair pair,
        object body)
    {
        using HttpRequestMessage request =
            new(HttpMethod.Post, url)
            {
                Content = JsonContent.Create(body)
            };

        pair.ApplyTo(request, rawToken);

        return await browser.SendAsync(request);
    }

    private static async Task<string[]> GenerateCodesAsync(
        HttpClient browser,
        Guid userId)
    {
        (string rawToken, _) =
            await SessionTestData.CreateAsync(
                Factory,
                userId,
                AuthLevel.Active);

        CsrfPair pair =
            await CsrfPair.FetchAsync(browser, rawToken);

        using HttpResponseMessage response =
            await SendAsync(
                browser,
                GenerateUrl,
                rawToken,
                pair,
                new { CurrentPassword = Password });

        Assert.That(
            response.StatusCode,
            Is.EqualTo(HttpStatusCode.OK));

        return await ReadCodesAsync(response);
    }

    private static async Task<string[]> ReadCodesAsync(
        HttpResponseMessage response)
    {
        using JsonDocument document =
            JsonDocument.Parse(
                await response.Content.ReadAsStringAsync());

        JsonElement root = document.RootElement;

        Assert.That(
            root.EnumerateObject().Select(property => property.Name),
            Is.EquivalentTo(new[] { "codes" }));

        return root.GetProperty("codes")
            .EnumerateArray()
            .Select(element => element.GetString() ?? string.Empty)
            .ToArray();
    }

    private static string ReadCookie(
        HttpResponseMessage response,
        string name)
    {
        if (!response.Headers.TryGetValues(
                "Set-Cookie",
                out IEnumerable<string>? values))
        {
            return string.Empty;
        }

        string prefix = name + "=";

        foreach (string value in values)
        {
            if (value.StartsWith(prefix, StringComparison.Ordinal))
            {
                string cookie = value.Split(';')[0];

                return Uri.UnescapeDataString(
                    cookie[prefix.Length..]);
            }
        }

        return string.Empty;
    }

    private static async Task<HttpStatusCode> MeStatusAsync(
        HttpClient browser,
        string rawToken)
    {
        using HttpRequestMessage request =
            new(HttpMethod.Get, "/api/auth/me");

        request.Headers.Add(
            "Cookie",
            $"{SessionCookie.Name}={rawToken}");

        using HttpResponseMessage response =
            await browser.SendAsync(request);

        return response.StatusCode;
    }

    private static void AssertNoStore(
        HttpResponseMessage response)
    {
        Assert.That(
            response.Headers.CacheControl?.NoStore,
            Is.True);
    }
}