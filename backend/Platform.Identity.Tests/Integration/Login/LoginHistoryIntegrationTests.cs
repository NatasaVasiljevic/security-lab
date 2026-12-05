using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;
using Npgsql;
using Platform.Audit.Contracts;
using Platform.Audit.Infrastructure.Persistence;
using Platform.Audit.Composition;
using Platform.Identity.Enums;
using Platform.Identity.Services.Sessions;
using Platform.Identity.Testing;
using Platform.Identity.Tests.Helpers;
using Platform.SessionSecurity.Contracts;

// IDN-22 TIM 09
namespace Platform.Identity.Tests.Integration.Login;

/// <summary>
/// IDN-22 through the real HTTP pipeline: Access (ACC-05), the session from PostgreSQL, the rate limit (SEC-04) and
/// the real audit reader over the audit schema of the same database. The caller only ever sees their own logins
/// (SEC-01), with a masked address (AUD-19) and no user id, token or failure reason (AUD-03). Events are seeded with
/// explicit times and every request uses an explicit range, so the results do not depend on the clock. That a real
/// login stores <c>sourceAddress</c> is covered by <c>LoginSourceAddressIntegrationTests</c>.
/// </summary>
[TestFixture]
[NonParallelizable]
[Category("IDN-22")]
public sealed class LoginHistoryIntegrationTests : IntegrationTestBase
{
    private const string Url = "/api/auth/login-history";
    private const string Password = "synthetic-password-2026";
    private const string UserA = "user-a@example.com";
    private const string UserB = "user-b@example.com";
    private const string FullAddress = "203.0.113.42";

    private static readonly DateTimeOffset Base = new(2026, 11, 10, 9, 0, 0, TimeSpan.Zero);
    private static readonly string Range =
        $"from={Uri.EscapeDataString(Base.AddDays(-30).ToString("O"))}&to={Uri.EscapeDataString(Base.ToString("O"))}";

    // Own host and client address, so this class has its own rate limiter partition (fewer than 30 requests).
    // Both are set in [OneTimeSetUp], which NUnit runs before any test of the class.
    private static WebApplicationFactory<Program> _host = null!;
    private static HttpClient _http = null!;

    [OneTimeSetUp]
    public async Task PrepareAuditSchemaAndHost()
    {
        await AuditPersistenceExtensions.MigrateAuditDatabaseAsync(TestDatabaseFixture.ConnectionString);
        _host = HostWithClientAddress(IPAddress.Parse("192.0.2.10"));
        _http = NewClient(_host);
    }

    [OneTimeTearDown]
    public void ReleaseHost()
    {
        _http.Dispose();
        _host.Dispose();
    }

    [Test]
    public async Task GetLoginHistory_UserAHasEvents_ShouldReturnOnlyOwnEventsNewestFirst()
    {
        // Arrange
        var (userA, tokenA) = await SignedInUserAsync(UserA);
        var (userB, _) = await SignedInUserAsync(UserB);
        await LoginAuditTestData.AddLoginAsync(Factory, userA, Base.AddHours(-2), succeeded: false);
        await LoginAuditTestData.AddLoginAsync(Factory, userA, Base.AddHours(-1));
        await LoginAuditTestData.AddLoginAsync(Factory, userB, Base.AddHours(-1));
        await LoginAuditTestData.AddLoginAsync(Factory, userB, Base.AddHours(-3));

        // Act
        using var response = await GetAsync($"{Url}?{Range}", tokenA);

        // Assert
        var items = await ItemsAsync(response);
        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(response.Headers.CacheControl?.NoStore, Is.True);
            Assert.That(items.Select(item => item.GetProperty("occurredAt").GetString()),
                Is.EqualTo(new[] { "2026-11-10T08:00:00Z", "2026-11-10T07:00:00Z" }));
            Assert.That(items.Select(item => item.GetProperty("succeeded").GetBoolean()),
                Is.EqualTo(new[] { true, false }));
        });
    }

    [TestCase("userId")]
    [TestCase("subjectId")]
    public async Task GetLoginHistory_QueryNamesUserB_ShouldStillReturnOnlyUserA(string parameter)
    {
        // Arrange
        var (userA, tokenA) = await SignedInUserAsync(UserA);
        var (userB, _) = await SignedInUserAsync(UserB);
        await LoginAuditTestData.AddLoginAsync(Factory, userA, Base.AddHours(-1));
        await LoginAuditTestData.AddLoginAsync(Factory, userB, Base.AddHours(-2));
        await LoginAuditTestData.AddLoginAsync(Factory, userB, Base.AddHours(-3));

        // Act
        using var response = await GetAsync($"{Url}?{Range}&{parameter}={userB}", tokenA);

        // Assert
        var items = await ItemsAsync(response);
        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(items.Select(item => item.GetProperty("occurredAt").GetString()),
                Is.EqualTo(new[] { "2026-11-10T08:00:00Z" }));
        });
    }

    [TestCase(null)]
    [TestCase("not-a-real-token")]
    public async Task GetLoginHistory_WithoutValidSession_ShouldReturn401_AndCallNoSource(string? token)
    {
        // Arrange
        var source = new Mock<ILoginHistorySource>(MockBehavior.Strict);
        using var host = HostWithSource(source.Object);
        using var client = NewClient(host);

        // Act
        using var response = await GetAsync(client, Url, token);

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        source.VerifyNoOtherCalls();
    }

    [Test]
    public async Task GetLoginHistory_MfaPendingSession_ShouldReturn401_AndCallNoSource()
    {
        // Arrange: the user passed only the password step. Access gives such a session no subject and the controller
        // refuses a caller that is not authenticated, so only removing both checks lets the request through.
        var user = await UserTestData.AddAsync(Factory, UserA, Password);
        var (token, _) = await SessionTestData.CreateAsync(Factory, user.Id, AuthLevel.MfaPending);
        var source = new Mock<ILoginHistorySource>(MockBehavior.Strict);
        using var host = HostWithSource(source.Object);
        using var client = NewClient(host);

        // Act
        using var response = await GetAsync(client, $"{Url}?{Range}", token);

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        source.VerifyNoOtherCalls();
    }

    [TestCase(SessionEnd.Revoked)]
    [TestCase(SessionEnd.Expired)]
    public async Task GetLoginHistory_RevokedOrExpiredSession_ShouldReturn401_AndCallNoSource(SessionEnd end)
    {
        // Arrange: IDN-07, a fully signed-in session that is revoked or expires gets 401 on the next request.
        var user = await UserTestData.AddAsync(Factory, UserA, Password);
        var (token, session) = await SessionTestData.CreateAsync(Factory, user.Id);
        if (end == SessionEnd.Revoked)
            await SessionTestData.RevokeAsync(session.Id);
        else
            await SessionTestData.ExpireForUserAsync(Factory, user.Id);
        var source = new Mock<ILoginHistorySource>(MockBehavior.Strict);
        using var host = HostWithSource(source.Object);
        using var client = NewClient(host);

        // Act
        using var response = await GetAsync(client, $"{Url}?{Range}", token);

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        source.VerifyNoOtherCalls();
    }

    [TestCase(AccountStatus.Blocked)]
    [TestCase(AccountStatus.Archived)]
    public async Task GetLoginHistory_BlockedOrArchivedAccount_ShouldReturn401_AndCallNoSource(AccountStatus status)
    {
        // Arrange: IDN-03, the session of a blocked or archived account is refused even though it was not revoked.
        var user = await UserTestData.AddAsync(Factory, UserA, Password);
        var (token, _) = await SessionTestData.CreateAsync(Factory, user.Id);
        await UserTestData.SetStatusAsync(Factory, user.Id, status);
        var source = new Mock<ILoginHistorySource>(MockBehavior.Strict);
        using var host = HostWithSource(source.Object);
        using var client = NewClient(host);

        // Act
        using var response = await GetAsync(client, $"{Url}?{Range}", token);

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        source.VerifyNoOtherCalls();
    }

    [TestCase("from=yesterday", "invalid_request")]
    [TestCase("outcome=SUCCEEDED", "invalid_request")]
    [TestCase("page=1e3", "invalid_request")]
    [TestCase("from=2026-11-10T00:00:00Z&to=2026-11-01T00:00:00Z", "invalid_time_range")]
    [TestCase("from=2026-08-01T00:00:00Z&to=2026-11-10T00:00:00Z", "range_too_large")]
    [TestCase("page=0", "invalid_page")]
    [TestCase("pageSize=0", "invalid_page_size")]
    public async Task GetLoginHistory_InvalidFilter_ShouldReturn400WithStableCode(string query, string expectedCode)
    {
        // Arrange
        var (_, token) = await SignedInUserAsync(UserA);

        // Act
        using var response = await GetAsync($"{Url}?{query}", token);

        // Assert
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(document.RootElement.GetProperty("code").GetString(), Is.EqualTo(expectedCode));
            Assert.That(document.RootElement.TryGetProperty("message", out _), Is.False);
        });
    }

    [Test]
    public async Task GetLoginHistory_RangeIsExactly90Days_ShouldReturn200()
    {
        // Arrange
        var (_, token) = await SignedInUserAsync(UserA);
        var from = Uri.EscapeDataString(Base.AddDays(-90).ToString("O"));
        var to = Uri.EscapeDataString(Base.ToString("O"));

        // Act
        using var response = await GetAsync($"{Url}?from={from}&to={to}", token);

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    [TestCase("50", HttpStatusCode.OK)]
    [TestCase("51", HttpStatusCode.BadRequest)]
    public async Task GetLoginHistory_PageSizeAtOrAboveLimit_ShouldReturnExpectedStatus(
        string pageSize, HttpStatusCode expected)
    {
        // Arrange
        var (_, token) = await SignedInUserAsync(UserA);

        // Act
        using var response = await GetAsync($"{Url}?{Range}&pageSize={pageSize}", token);

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(expected));
    }

    [Test]
    public async Task GetLoginHistory_EventHasSourceAddress_ShouldReturnMaskedAddressOnly()
    {
        // Arrange
        var (userA, token) = await SignedInUserAsync(UserA);
        await LoginAuditTestData.AddLoginAsync(Factory, userA, Base.AddHours(-1), sourceAddress: FullAddress);

        // Act
        using var response = await GetAsync($"{Url}?{Range}", token);

        // Assert
        var body = await response.Content.ReadAsStringAsync();
        var item = (await ItemsAsync(response)).Single();
        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(item.GetProperty("maskedSourceAddress").GetString(), Is.EqualTo("203.0.113.*"));
            Assert.That(body, Does.Not.Contain(FullAddress));
        });
    }

    [Test]
    public async Task GetLoginHistory_OnlyEventIsOutsideRange_ShouldReturnEmptyList()
    {
        // Arrange: no outcome filter, so only the time range can leave the event out.
        var (userA, token) = await SignedInUserAsync(UserA);
        await LoginAuditTestData.AddLoginAsync(Factory, userA, Base.AddDays(-60));

        // Act
        using var response = await GetAsync($"{Url}?{Range}", token);

        // Assert
        var items = await ItemsAsync(response);
        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(items, Is.Empty);
        });
    }

    [Test]
    public async Task GetLoginHistory_EventsOnAndJustOutsideBounds_ShouldReturnOnlyEventsOnBounds()
    {
        // Arrange: both bounds are inclusive and 1 ms outside either bound is out. No outcome filter, so only the
        // time range decides.
        var (userA, token) = await SignedInUserAsync(UserA);
        var from = Base.AddDays(-1);
        var to = Base;
        await LoginAuditTestData.AddLoginAsync(Factory, userA, from.AddMilliseconds(-1));
        await LoginAuditTestData.AddLoginAsync(Factory, userA, from);
        await LoginAuditTestData.AddLoginAsync(Factory, userA, to);
        await LoginAuditTestData.AddLoginAsync(Factory, userA, to.AddMilliseconds(1));

        // Act
        using var response = await GetAsync($"{Url}?from={Escape(from)}&to={Escape(to)}", token);

        // Assert
        var items = await ItemsAsync(response);
        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(items.Select(item => item.GetProperty("occurredAt").GetString()),
                Is.EqualTo(new[] { "2026-11-10T09:00:00Z", "2026-11-09T09:00:00Z" }));
        });
    }

    [Test]
    public async Task GetLoginHistory_FailedAndAddressedEvents_ShouldReturnNoUserIdTokenOrReasonCode()
    {
        // Arrange
        var (userA, token) = await SignedInUserAsync(UserA);
        await LoginAuditTestData.AddLoginAsync(Factory, userA, Base.AddHours(-1), succeeded: false);
        await LoginAuditTestData.AddLoginAsync(Factory, userA, Base.AddHours(-2), sourceAddress: FullAddress);

        // Act
        using var response = await GetAsync($"{Url}?{Range}", token);

        // Assert
        var body = await response.Content.ReadAsStringAsync();
        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(body, Does.Not.Contain(userA.ToString()));
            Assert.That(body, Does.Not.Contain(token));
            Assert.That(body, Does.Not.Contain("reasonCode").And.Not.Contain("invalid_credentials"));
            Assert.That(body, Does.Not.Contain(FullAddress));
            Assert.That(body, Does.Not.Contain("userId").And.Not.Contain("subjectId"));
        });
    }

    // #326: the real AuditLoginHistorySource over a reader whose database fails.
    [Test]
    public async Task GetLoginHistory_AuditDatabaseFails_ShouldReturn503WithStableCodeOnly()
    {
        // Arrange
        var (_, token) = await SignedInUserAsync(UserA);
        var reader = new Mock<IAccountLoginEventReader>(MockBehavior.Strict);
        reader
            .Setup(r => r.ReadAsync(
                It.IsAny<Guid>(), It.IsAny<DateTimeOffset>(), It.IsAny<DateTimeOffset>(), It.IsAny<AuditOutcome?>(),
                It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new NpgsqlException("synthetic connection failure to audit-db"));
        using var host = HostWithReader(reader.Object);
        using var client = NewClient(host);

        // Act
        using var response = await GetAsync(client, $"{Url}?{Range}", token);

        // Assert
        var body = await response.Content.ReadAsStringAsync();
        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
            Assert.That(body, Is.EqualTo("{\"code\":\"login_history_unavailable\"}"));
            Assert.That(response.Headers.CacheControl?.NoStore, Is.True);
        });
    }

    // #326: the real reader and EF Core execution strategy against an audit database that cannot be reached (a
    // closed port). EF wraps the connection error in InvalidOperationException; the answer is still 503.
    [Test]
    public async Task GetLoginHistory_AuditDatabaseUnreachable_ShouldReturn503WithStableCodeOnly()
    {
        // Arrange
        var (_, token) = await SignedInUserAsync(UserA);
        using var host = HostWithUnreachableAuditDatabase();
        using var client = NewClient(host);

        // Act
        using var response = await GetAsync(client, $"{Url}?{Range}", token);

        // Assert
        var body = await response.Content.ReadAsStringAsync();
        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
            Assert.That(body, Is.EqualTo("{\"code\":\"login_history_unavailable\"}"));
        });
    }

    [Test]
    public async Task GetLoginHistory_After30RequestsInAMinute_ShouldReturn429()
    {
        // Arrange: a fresh host has its own limiter; every request comes from the same client address.
        // SEC-04 sets 30 per minute, so the number is written out instead of read from the policy.
        const int allowedPerMinute = 30;
        using var host = HostWithClientAddress(IPAddress.Parse("192.0.2.30"));
        using var client = NewClient(host);
        var (_, token) = await SignedInUserAsync(UserA);
        var statuses = new List<HttpStatusCode>();
        for (var request = 0; request < allowedPerMinute; request++)
        {
            using var allowed = await GetAsync(client, $"{Url}?{Range}", token);
            statuses.Add(allowed.StatusCode);
        }

        // Act
        using var limited = await GetAsync(client, $"{Url}?{Range}", token);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(statuses, Is.All.EqualTo(HttpStatusCode.OK));
            Assert.That(limited.StatusCode, Is.EqualTo(HttpStatusCode.TooManyRequests));
            Assert.That(limited.Headers.Contains("Retry-After"), Is.True);
        });
    }

    [Test]
    public async Task GetLoginHistory_SecondAddressAfterFirstIsLimited_ShouldReturn200()
    {
        // Arrange: one fresh host, so both addresses go through the same limiter. The address is set per request.
        // The first address uses its 30 requests and is then limited.
        const int allowedPerMinute = 30;
        using var host = Factory.WithWebHostBuilder(_ => { });
        var (_, token) = await SignedInUserAsync(UserA);
        var firstAddressStatuses = new List<int>();
        for (var request = 0; request <= allowedPerMinute; request++)
            firstAddressStatuses.Add(await StatusFromAddressAsync(host, "192.0.2.40", token));

        // Act
        var secondAddressStatus = await StatusFromAddressAsync(host, "192.0.2.41", token);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(firstAddressStatuses.Take(allowedPerMinute), Is.All.EqualTo(StatusCodes.Status200OK));
            Assert.That(firstAddressStatuses[^1], Is.EqualTo(StatusCodes.Status429TooManyRequests));
            Assert.That(secondAddressStatus, Is.EqualTo(StatusCodes.Status200OK));
        });
    }

    /// <summary>IDN-07: how a fully signed-in session stops being valid before the next request.</summary>
    public enum SessionEnd
    {
        Revoked,
        Expired,
    }

    private static async Task<(Guid UserId, string Token)> SignedInUserAsync(string email)
    {
        var user = await UserTestData.AddAsync(Factory, email, Password);
        var session = await SessionTestData.CreateAsync(Factory, user.Id);
        return (user.Id, session.RawToken);
    }

    // A variant of the class host with the given login history source.
    private static WebApplicationFactory<Program> HostWithSource(ILoginHistorySource source) =>
        _host.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<ILoginHistorySource>();
            services.AddSingleton(source);
        }));

    // A variant of the class host with the given audit reader under the real AuditLoginHistorySource.
    private static WebApplicationFactory<Program> HostWithReader(IAccountLoginEventReader reader) =>
        _host.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IAccountLoginEventReader>();
            services.AddSingleton(reader);
        }));

    // A variant of the class host whose AuditDbContext points at a closed local port, as in AuditStoreFailureTests:
    // the connection fails at once, without Docker and without touching the shared database.
    private static WebApplicationFactory<Program> HostWithUnreachableAuditDatabase() =>
        _host.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<AuditDbContext>();
            services.RemoveAll<DbContextOptions<AuditDbContext>>();
            services.RemoveAll<IDbContextOptionsConfiguration<AuditDbContext>>();
            services.AddDbContext<AuditDbContext>(options => options.UseNpgsql(
                "Host=127.0.0.1;Port=1;Database=unreachable;Username=test;Password=synthetic;Timeout=1;Pooling=false"));
        }));

    private static string Escape(DateTimeOffset time) => Uri.EscapeDataString(time.ToString("O"));

    // Sends one request straight to the test server, so the client address can differ per request.
    private static async Task<int> StatusFromAddressAsync(
        WebApplicationFactory<Program> host, string address, string token)
    {
        var context = await host.Server.SendAsync(http =>
        {
            http.Request.Method = HttpMethods.Get;
            http.Request.Path = Url;
            http.Request.QueryString = new QueryString($"?{Range}");
            http.Request.Headers.Cookie = $"{SessionCookie.Name}={token}";
            http.Connection.RemoteIpAddress = IPAddress.Parse(address);
        });
        return context.Response.StatusCode;
    }

    // Cookies are sent explicitly per request, so no cookie jar can hide a stale or missing cookie.
    private static HttpClient NewClient(WebApplicationFactory<Program> factory) =>
        factory.CreateCsrfClient(new WebApplicationFactoryClientOptions { HandleCookies = false });

    private static Task<HttpResponseMessage> GetAsync(string url, string? token) => GetAsync(_http, url, token);

    private static async Task<HttpResponseMessage> GetAsync(HttpClient client, string url, string? token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (token is not null)
            request.Headers.Add("Cookie", $"{SessionCookie.Name}={token}");
        return await client.SendAsync(request);
    }

    private static async Task<IReadOnlyList<JsonElement>> ItemsAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.GetProperty("items").EnumerateArray().Select(item => item.Clone()).ToArray();
    }
}
