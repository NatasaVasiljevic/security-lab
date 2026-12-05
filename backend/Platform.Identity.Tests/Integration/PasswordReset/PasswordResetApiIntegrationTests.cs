using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Platform.Identity.Entities;
using Platform.Identity.Services.Csrf;
using Platform.Identity.Services.Sessions;
using Platform.Identity.Testing;
using Platform.Identity.Tests.Helpers;
using Platform.Identity.Tests.Integration.Persistence.PasswordReset;
using Platform.Identity.Models.PasswordReset;

namespace Platform.Identity.Tests.Integration.PasswordReset;

[TestFixture]
[NonParallelizable]
[Category("IDN-04")]
public sealed class PasswordResetApiIntegrationTests
    : PasswordResetCompletionIntegrationTestBase
{
    private const string RequestUrl =
        "/api/auth/password-reset/request";

    private const string CompleteUrl =
        "/api/auth/password-reset/complete";

    [Test]
    public async Task RequestReset_ExistingAndUnknownAccount_ShouldReturnIdenticalResponse()
    {
        // Arrange
        UserAccount account = await CreateAccountAsync();

        using HttpClient http = Factory.CreateDefaultClient();

        CsrfPair pair = await CsrfPair.FetchAsync(http);

        using HttpRequestMessage existing =
            ResetRequest(account.Email);

        using HttpRequestMessage unknown =
            ResetRequest("unknown@example.test");

        pair.ApplyTo(existing);
        pair.ApplyTo(unknown);

        // Act
        using HttpResponseMessage first =
            await http.SendAsync(existing);

        using HttpResponseMessage second =
            await http.SendAsync(unknown);

        // Assert
        Assert.That(
            first.StatusCode,
            Is.EqualTo(HttpStatusCode.Accepted));

        Assert.That(
            second.StatusCode,
            Is.EqualTo(HttpStatusCode.Accepted));

        Assert.That(
            await first.Content.ReadAsStringAsync(),
            Is.EqualTo(await second.Content.ReadAsStringAsync()));

        Assert.That(first.Headers.CacheControl?.NoStore, Is.True);
        Assert.That(second.Headers.CacheControl?.NoStore, Is.True);
    }

    [Test]
    public async Task RequestReset_InvalidEmail_ShouldReturn400()
    {
        // Arrange
        using HttpClient http = Factory.CreateDefaultClient();

        CsrfPair pair = await CsrfPair.FetchAsync(http);

        using HttpRequestMessage request =
            ResetRequest("invalid-email");

        pair.ApplyTo(request);

        // Act
        using HttpResponseMessage response =
            await http.SendAsync(request);

        // Assert
        Assert.That(
            response.StatusCode,
            Is.EqualTo(HttpStatusCode.BadRequest));

        Assert.That(
            await ReadCodeAsync(response),
            Is.EqualTo("invalid_email"));
    }

    [Test]
    public async Task RequestReset_WithoutCsrfToken_ShouldReturn403()
    {
        // Arrange
        using HttpClient http = Factory.CreateDefaultClient();

        using HttpRequestMessage request =
            ResetRequest("account@example.test");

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
    }

    [Test]
    public async Task CompleteReset_WithoutCsrfToken_ShouldReturn403_AndKeepTokenUnused()
    {
        // Arrange
        UserAccount account = await CreateAccountAsync();

        IssuedResetToken token =
            await IssueTokenAsync(account.Id);

        using HttpClient http = Factory.CreateDefaultClient();

        using HttpRequestMessage request =
            CompletionRequest(token.RawToken, NewPassword);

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

        await AssertTokenStateAsync(token.Id, false);

        await AssertPasswordAsync(
            account.Id,
            OldPassword,
            NewPassword);
    }

    [Test]
    public async Task CompleteReset_InvalidToken_ShouldReturn400()
    {
        // Arrange
        using HttpClient http = Factory.CreateDefaultClient();

        CsrfPair pair = await CsrfPair.FetchAsync(http);

        using HttpRequestMessage request =
            CompletionRequest("invalid-token", NewPassword);

        pair.ApplyTo(request);

        // Act
        using HttpResponseMessage response =
            await http.SendAsync(request);

        // Assert
        Assert.That(
            response.StatusCode,
            Is.EqualTo(HttpStatusCode.BadRequest));

        Assert.That(
            await ReadCodeAsync(response),
            Is.EqualTo("invalid_reset_token"));
    }

    [Test]
    public async Task CompleteReset_ExpiredToken_ShouldReturn400_AndKeepPassword()
    {
        // Arrange
        UserAccount account = await CreateAccountAsync();

        IssuedResetToken token =
            await IssueTokenAsync(
                account.Id,
                createdMinutesAgo: 60,
                lifetimeMinutes: 30);

        using HttpClient http = Factory.CreateDefaultClient();

        CsrfPair pair = await CsrfPair.FetchAsync(http);

        using HttpRequestMessage request =
            CompletionRequest(token.RawToken, NewPassword);

        pair.ApplyTo(request);

        // Act
        using HttpResponseMessage response =
            await http.SendAsync(request);

        // Assert
        Assert.That(
            response.StatusCode,
            Is.EqualTo(HttpStatusCode.BadRequest));

        Assert.That(
            await ReadCodeAsync(response),
            Is.EqualTo("invalid_reset_token"));

        await AssertTokenStateAsync(token.Id, false);

        await AssertPasswordAsync(
            account.Id,
            OldPassword,
            NewPassword);
    }

    [Test]
    public async Task CompleteReset_InvalidNewPassword_ShouldReturn400_AndKeepTokenUnused()
    {
        // Arrange
        UserAccount account = await CreateAccountAsync();

        IssuedResetToken token =
            await IssueTokenAsync(account.Id);

        using HttpClient http = Factory.CreateDefaultClient();

        CsrfPair pair = await CsrfPair.FetchAsync(http);

        using HttpRequestMessage request =
            CompletionRequest(token.RawToken, "weak");

        pair.ApplyTo(request);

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

        await AssertTokenStateAsync(token.Id, false);

        await AssertPasswordAsync(
            account.Id,
            OldPassword,
            "weak");
    }

    [Test]
    public async Task CompleteReset_ValidToken_ShouldReturn204_AndRevokeOnlyOwnerSessions()
    {
        // Arrange
        UserAccount account = await CreateAccountAsync();

        UserAccount other = await CreateAccountAsync();

        IssuedResetToken token =
            await IssueTokenAsync(account.Id);

        IssuedResetToken secondToken =
            await IssueTokenAsync(account.Id);

        IssuedResetToken otherToken =
            await IssueTokenAsync(other.Id);

        (string rawToken, Session session) =
            await SessionTestData.CreateAsync(Factory, account.Id);

        (string otherRawToken, Session otherSession) =
            await SessionTestData.CreateAsync(Factory, other.Id);

        using HttpClient http = Factory.CreateDefaultClient();

        CsrfPair pair = await CsrfPair.FetchAsync(http);

        using HttpRequestMessage request =
            CompletionRequest(token.RawToken, NewPassword);

        pair.ApplyTo(request);

        // Act
        using HttpResponseMessage response =
            await http.SendAsync(request);

        // Assert
        Assert.That(
            response.StatusCode,
            Is.EqualTo(HttpStatusCode.NoContent));

        Assert.That(response.Headers.CacheControl?.NoStore, Is.True);

        Assert.That(
            await response.Content.ReadAsStringAsync(),
            Is.Empty);

        await AssertPasswordAsync(
            account.Id,
            NewPassword,
            OldPassword);

        await AssertPasswordAsync(
            other.Id,
            OldPassword,
            NewPassword);

        await AssertTokenStateAsync(token.Id, true);
        await AssertTokenStateAsync(otherToken.Id, false);

        Assert.That(
            await GetAsync<PasswordResetToken>(secondToken.Id),
            Is.Null);

        Assert.That(
            await MeStatusAsync(http, rawToken),
            Is.EqualTo(HttpStatusCode.Unauthorized));

        Assert.That(
            await MeStatusAsync(http, otherRawToken),
            Is.EqualTo(HttpStatusCode.OK));
    }

    [Test]
    public async Task CompleteReset_ReusedToken_ShouldReturn400_AndKeepNewPassword()
    {
        // Arrange
        UserAccount account = await CreateAccountAsync();

        IssuedResetToken token =
            await IssueTokenAsync(account.Id);

        using HttpClient http = Factory.CreateDefaultClient();

        CsrfPair pair = await CsrfPair.FetchAsync(http);

        using HttpRequestMessage first =
            CompletionRequest(token.RawToken, NewPassword);

        pair.ApplyTo(first);

        using HttpResponseMessage initial =
            await http.SendAsync(first);

        Assert.That(
            initial.StatusCode,
            Is.EqualTo(HttpStatusCode.NoContent));

        using HttpRequestMessage replay =
            CompletionRequest(token.RawToken, AnotherPassword);

        pair.ApplyTo(replay);

        // Act
        using HttpResponseMessage response =
            await http.SendAsync(replay);

        // Assert
        Assert.That(
            response.StatusCode,
            Is.EqualTo(HttpStatusCode.BadRequest));

        Assert.That(
            await ReadCodeAsync(response),
            Is.EqualTo("invalid_reset_token"));

        await AssertTokenStateAsync(token.Id, true);

        await AssertPasswordAsync(
            account.Id,
            NewPassword,
            AnotherPassword);
    }

    private static HttpRequestMessage ResetRequest(string email) =>
        new(HttpMethod.Post, RequestUrl)
        {
            Content = JsonContent.Create(new { email })
        };

    private static HttpRequestMessage CompletionRequest(
        string token,
        string newPassword) =>
        new(HttpMethod.Post, CompleteUrl)
        {
            Content = JsonContent.Create(new
            {
                token,
                newPassword
            })
        };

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

    private static async Task<HttpStatusCode> MeStatusAsync(
        HttpClient http,
        string rawToken)
    {
        using HttpRequestMessage request =
            new(HttpMethod.Get, "/api/auth/me");

        request.Headers.Add(
            "Cookie",
            $"{SessionCookie.Name}={rawToken}");

        using HttpResponseMessage response =
            await http.SendAsync(request);

        return response.StatusCode;
    }
}