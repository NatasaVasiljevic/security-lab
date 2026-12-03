using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;
using Platform.Audit.Composition;
using Platform.Audit.Contracts;
using Platform.Identity.Enums;
using Platform.Identity.Services.Sessions;
using Platform.Identity.Testing;
using Platform.Identity.Tests.Helpers;

namespace Platform.Identity.Tests.Integration.Accounts;

/// <summary>
/// IDN-01 over HTTP: POST /api/admin/accounts through the real pipeline (session, ACC-05 access, CSRF).
/// Positive and negative cases from chapter 8 of the specification: only a configured administrator with a valid
/// session and CSRF token creates an account; everybody else is refused and nothing is stored.
/// </summary>
[TestFixture, NonParallelizable, Category("IDN-01")]
public sealed class CreateAccountEndpointIntegrationTests : IntegrationTestBase
{
    private const string Url = "/api/admin/accounts";
    private const string StrongPassword = "Str0ng-Password!2026";

    private static readonly Guid AdminId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    // CreateAccountPolicy allows only the ids in Identity:AdminAccountIds.
    private WebApplicationFactory<Program> _host = null!;
    private HttpClient _client = null!;

    [OneTimeSetUp]
    public async Task SetUpHost()
    {
        await AuditPersistenceExtensions.MigrateAuditDatabaseAsync(TestDatabaseFixture.ConnectionString);
        _host = Factory.WithWebHostBuilder(builder =>
            builder.UseSetting("Identity:AdminAccountIds:0", AdminId.ToString("D")));
        _client = _host.CreateCsrfClient();
    }

    [OneTimeTearDown]
    public void TearDownHost()
    {
        _client.Dispose();
        _host.Dispose();
    }

    [Test]
    public async Task CreateAccount_AdministratorWithValidInput_ShouldReturn201_AndStoreTheAccount()
    {
        // Arrange
        var token = await AdministratorSessionAsync();
        var email = NewEmail();

        // Act
        using var response = await PostAsync(new { email, password = StrongPassword }, token);

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        var body = await response.Content.ReadFromJsonAsync<CreatedBody>();
        Assert.That(body?.Id, Is.Not.Null);
        Assert.That(response.Headers.Location?.ToString(), Is.EqualTo($"{Url}/{body!.Id}"));

        var stored = await UserTestData.GetByEmailAsync(Factory, email);
        Assert.That(stored?.Id, Is.EqualTo(body.Id));
    }

    [Test]
    public async Task CreateAccount_AdministratorWithValidInput_ShouldNotEchoThePassword()
    {
        // Arrange
        var token = await AdministratorSessionAsync();

        // Act
        using var response = await PostAsync(new { email = NewEmail(), password = StrongPassword }, token);

        // Assert
        Assert.That(await response.Content.ReadAsStringAsync(), Does.Not.Contain(StrongPassword));
    }

    [Test]
    public async Task CreateAccount_EmailAlreadyTaken_ShouldReturn409_AndKeepOneAccount()
    {
        // Arrange
        var token = await AdministratorSessionAsync();
        var email = NewEmail();
        using (await PostAsync(new { email, password = StrongPassword }, token)) { }

        // Act
        using var response = await PostAsync(new { email = email.ToUpperInvariant(), password = StrongPassword }, token);

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        Assert.That(await UserTestData.CountByEmailAsync(Factory, email), Is.EqualTo(1));
    }

    [TestCase("not-an-email", StrongPassword)]
    [TestCase("valid@example.com", "weak")]
    public async Task CreateAccount_InvalidInput_ShouldReturn400_AndStoreNothing(string email, string password)
    {
        // Arrange
        var token = await AdministratorSessionAsync();

        // Act
        using var response = await PostAsync(new { email, password }, token);

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(await UserTestData.CountByEmailAsync(Factory, email), Is.EqualTo(0));
    }

    [Test]
    public async Task CreateAccount_NullBody_ShouldReturn400()
    {
        // Arrange
        var token = await AdministratorSessionAsync();

        // Act
        using var response = await PostAsync(null, token);

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
    }

    [Test]
    public async Task CreateAccount_StudentSession_ShouldReturn403_AndStoreNothing()
    {
        // Arrange: a valid session of an account that is not in Identity:AdminAccountIds.
        var student = await UserTestData.AddAsync(Factory, NewEmail(), StrongPassword);
        var (token, _) = await SessionTestData.CreateAsync(Factory, student.Id);
        var email = NewEmail();

        // Act
        using var response = await PostAsync(new { email, password = StrongPassword }, token);

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(await UserTestData.CountByEmailAsync(Factory, email), Is.EqualTo(0));
    }

    [Test]
    public async Task CreateAccount_AdministratorWhoseAccountIsBlocked_ShouldBeRefused_AndStoreNothing()
    {
        // Arrange: IDN-03, a session row of a blocked account is refused on use (defense in depth).
        var token = await AdministratorSessionAsync();
        await UserTestData.SetStatusAsync(Factory, AdminId, AccountStatus.Blocked);
        var email = NewEmail();

        // Act
        using var response = await PostAsync(new { email, password = StrongPassword }, token);

        // Assert
        Assert.That((int)response.StatusCode, Is.AnyOf(401, 403));
        Assert.That(await UserTestData.CountByEmailAsync(Factory, email), Is.EqualTo(0));
    }

    [Test]
    public async Task CreateAccount_WithoutSession_ShouldReturn401_AndStoreNothing()
    {
        // Arrange
        var email = NewEmail();

        // Act
        using var response = await PostAsync(new { email, password = StrongPassword }, sessionToken: null);

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(await UserTestData.CountByEmailAsync(Factory, email), Is.EqualTo(0));
    }

    [Test]
    public async Task CreateAccount_WithoutCsrfToken_ShouldReturn403_AndStoreNothing()
    {
        // Arrange: SEC-03, a client that sends the session cookie but no X-CSRF-TOKEN (a cross-site form).
        var token = await AdministratorSessionAsync();
        using var plainClient = _host.CreateClient();
        var email = NewEmail();

        // Act
        using var request = new HttpRequestMessage(HttpMethod.Post, Url)
        {
            Content = JsonContent.Create(new { email, password = StrongPassword })
        };
        request.Headers.Add("Cookie", $"{SessionCookie.Name}={token}");
        using var response = await plainClient.SendAsync(request);

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(await UserTestData.CountByEmailAsync(Factory, email), Is.EqualTo(0));
    }

    [Test]
    public async Task CreateAccount_LimitExceeded_ShouldReturn429_AndStoreNothing()
    {
        // SEC-04: the limit sits on POST /api/admin/accounts; a refused request never reaches the handler.
        // Arrange
        var token = await AdministratorSessionAsync();
        var refusedEmail = NewEmail();
        var trustedAudit = new Mock<ITrustedAuditWriter>();
        trustedAudit
            .Setup(writer => writer.WriteAsync(
                It.IsAny<AuditEventDraft>(), It.IsAny<AuditContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(AuditWriteResult.Recorded(Guid.NewGuid()));
        using var limited = HostWithAccountCreateLimit(permitLimit: 2, trustedAudit.Object);
        using var client = limited.CreateCsrfClient();

        // Act
        using var first = await PostAsync(client, new { email = NewEmail(), password = StrongPassword }, token);
        using var second = await PostAsync(client, new { email = NewEmail(), password = StrongPassword }, token);
        using var refused = await PostAsync(client, new { email = refusedEmail, password = StrongPassword }, token);

        // Assert
        Assert.That(first.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        Assert.That(second.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.TooManyRequests));
        Assert.That(refused.Headers.RetryAfter?.Delta?.TotalSeconds, Is.InRange(1.0, (double)LimitWindowSeconds),
            "Retry-After must point inside the policy window, never past it");
        Assert.That(await refused.Content.ReadAsStringAsync(), Does.Contain("rate_limited"));
        Assert.That(await UserTestData.CountByEmailAsync(Factory, refusedEmail), Is.EqualTo(0));
        // The account-create policy writes no throttle event; the login and MFA throttle events belong to their routes.
        trustedAudit.Verify(writer => writer.WriteAsync(
                It.Is<AuditEventDraft>(draft =>
                    draft.EventType == AuditEventTypes.AuthLoginThrottled ||
                    draft.EventType == AuditEventTypes.AuthMfaThrottled),
                It.IsAny<AuditContext>(), It.IsAny<CancellationToken>()),
            Times.Never());
    }

    // ---------- Helpers ----------

    private const int LimitWindowSeconds = 60;

    // SEC-04: a lower limit for the rate-limit test only; the class host keeps the configured one. The trusted Audit
    // writer is a mock, so the test can prove that a refusal of this policy writes no throttle event.
    private static WebApplicationFactory<Program> HostWithAccountCreateLimit(
        int permitLimit,
        ITrustedAuditWriter trustedAudit) =>
        Factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Identity:AdminAccountIds:0", AdminId.ToString("D"));
            builder.UseSetting("RateLimiting:AccountCreate:PermitLimit", permitLimit.ToString());
            builder.UseSetting("RateLimiting:AccountCreate:WindowSeconds", LimitWindowSeconds.ToString());
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<ITrustedAuditWriter>();
                services.AddSingleton(trustedAudit);
            });
        });

    private sealed record CreatedBody(Guid Id);

    private static string NewEmail() => $"user-{Guid.NewGuid():N}@example.com";

    private static async Task<string> AdministratorSessionAsync()
    {
        await UserTestData.AddAdministratorAsync(Factory, AdminId, "admin@example.com");
        var (token, _) = await SessionTestData.CreateAsync(Factory, AdminId);
        return token;
    }

    private Task<HttpResponseMessage> PostAsync(object? body, string? sessionToken) =>
        PostAsync(_client, body, sessionToken);

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, object? body, string? sessionToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Url) { Content = JsonContent.Create(body) };
        if (sessionToken is not null)
            request.Headers.Add("Cookie", $"{SessionCookie.Name}={sessionToken}");
        return await client.SendAsync(request);
    }
}