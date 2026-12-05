using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Platform.Api.Modules.SessionSecurity.LoginHistory;
using Platform.Identity.Enums;
using Platform.Identity.Models.Sessions;
using Platform.SessionSecurity.Application;
using Platform.SessionSecurity.Contracts;
using Platform.SessionSecurity.Domain;
using Platform.SessionSecurity.Infrastructure;
using Platform.Tests.SessionSecurity.TestDoubles;

// IDN-22 TIM 09
namespace Platform.Tests.SessionSecurity.Api;

// The controller without a database or the HTTP pipeline: subject from the identity context only,
// stable error codes, no-store, and an allowlisted body. Access and the rate limit are covered by the
// integration tests.
[TestFixture]
public sealed class LoginHistoryControllerTests
{
    private const string FullAddress = "203.0.113.42";

    private static readonly Guid UserA = Guid.Parse("a1a1a1a1-0000-0000-0000-000000000001");
    private static readonly Guid UserB = Guid.Parse("b2b2b2b2-0000-0000-0000-000000000002");
    private static readonly Guid SessionHandle = Guid.Parse("c3c3c3c3-0000-0000-0000-000000000003");
    private static readonly DateTimeOffset Now = new(2026, 11, 10, 9, 0, 0, TimeSpan.Zero);

    [Test]
    public async Task Get_WhenSessionIsMfaPending_Returns401AndCallsNoSource()
    {
        // The shape SessionIdentityContext gives a session that only passed the password step: the user and the
        // session handle are known, but the caller is not authenticated. Only IsAuthenticated stops it here.
        var source = Source();
        var controller = Controller(new CallerIdentity(false, UserA, AuthLevel.MfaPending, SessionHandle), source);

        var result = await controller.Get(null, null, null, null, null, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(StatusOf(result), Is.EqualTo(StatusCodes.Status401Unauthorized));
            Assert.That(CodeOf(result), Is.EqualTo("unauthenticated"));
            Assert.That(source.CallCount, Is.Zero);
            Assert.That(controller.Response.Headers.CacheControl.ToString(), Is.EqualTo("no-store"));
        });
    }

    [Test]
    public async Task Get_WhenIdentityHasNoCaller_Returns401AndCallsNoSource()
    {
        var source = Source();
        var controller = Controller(null, source);

        var result = await controller.Get(null, null, null, null, null, CancellationToken.None);

        Assert.That(StatusOf(result), Is.EqualTo(StatusCodes.Status401Unauthorized));
        Assert.That(source.CallCount, Is.Zero);
    }

    [Test]
    public async Task Get_WhenCallerIsAuthenticated_ReadsOnlyTheCallersEvents()
    {
        var source = Source();
        var controller = Controller(Caller(UserA), source);

        var result = await controller.Get(null, null, null, null, null, CancellationToken.None);

        // Safe: the controller answers an authenticated caller with Ok(body), so the value is set.
        var body = (LoginHistoryResponse)((OkObjectResult)result).Value!;
        Assert.Multiple(() =>
        {
            Assert.That(source.RequestedSubjectIds, Is.EqualTo(new[] { UserA.ToString("D") }));
            Assert.That(body.Items, Has.Count.EqualTo(1));
            Assert.That(body.Items[0].MaskedSourceAddress, Is.EqualTo("203.0.113.*"));
            Assert.That(body.Items[0].OccurredAt.Kind, Is.EqualTo(DateTimeKind.Utc));
            Assert.That(body.Page, Is.EqualTo(1));
            Assert.That(body.PageSize, Is.EqualTo(20));
            Assert.That(controller.Response.Headers.CacheControl.ToString(), Is.EqualTo("no-store"));
        });
    }

    [TestCase("bad", null, null, null, null, "invalid_request")]
    [TestCase(null, null, "SUCCEEDED", null, null, "invalid_request")]
    [TestCase(null, null, null, "1e3", null, "invalid_request")]
    [TestCase("2026-11-10T00:00:00Z", "2026-11-01T00:00:00Z", null, null, null, "invalid_time_range")]
    [TestCase("2026-08-01T00:00:00Z", "2026-11-10T00:00:00Z", null, null, null, "range_too_large")]
    [TestCase(null, null, null, "0", null, "invalid_page")]
    [TestCase(null, null, null, null, "51", "invalid_page_size")]
    [TestCase(null, null, null, null, "0", "invalid_page_size")]
    public async Task Get_WithInvalidFilter_Returns400WithStableCodeAndCallsNoSource(
        string? from, string? to, string? outcome, string? page, string? pageSize, string expectedCode)
    {
        var source = Source();
        var controller = Controller(Caller(UserA), source);

        var result = await controller.Get(from, to, outcome, page, pageSize, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(StatusOf(result), Is.EqualTo(StatusCodes.Status400BadRequest));
            Assert.That(CodeOf(result), Is.EqualTo(expectedCode));
            Assert.That(source.CallCount, Is.Zero);
        });
    }

    [Test]
    public async Task Get_ErrorBodyHasOnlyCode()
    {
        var controller = Controller(Caller(UserA), Source());

        var result = await controller.Get(null, null, null, null, "51", CancellationToken.None);

        var json = JsonSerializer.Serialize(((ObjectResult)result).Value);
        Assert.That(json, Is.EqualTo("{\"code\":\"invalid_page_size\"}"));
    }

    [Test]
    public async Task Get_ResponseContainsNoUserIdHandleOrFullAddress()
    {
        var controller = Controller(Caller(UserA), Source());

        var result = await controller.Get(null, null, null, null, null, CancellationToken.None);

        var json = JsonSerializer.Serialize(((OkObjectResult)result).Value);
        Assert.Multiple(() =>
        {
            Assert.That(json, Does.Not.Contain(UserA.ToString("D")));
            Assert.That(json, Does.Not.Contain(SessionHandle.ToString("D")));
            Assert.That(json, Does.Not.Contain(FullAddress));
            Assert.That(json, Does.Not.Contain("reasonCode"));
            Assert.That(json, Does.Not.Contain("SubjectId"));
        });
    }

    [TestCase("Cancelled")]
    [TestCase("InvalidRequest")]
    [TestCase("Unspecified")]
    public async Task Get_WhenSearchIsRejectedWithAnotherCode_Returns400WithGenericCode(string code)
    {
        var controller = Controller(Caller(UserA), new RejectingLoginHistorySearch(code));

        var result = await controller.Get(null, null, null, null, null, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(StatusOf(result), Is.EqualTo(StatusCodes.Status400BadRequest));
            Assert.That(CodeOf(result), Is.EqualTo("invalid_request"));
            Assert.That(controller.Response.Headers.CacheControl.ToString(), Is.EqualTo("no-store"));
        });
    }

    [Test]
    public async Task Get_WhenTheSourceIsUnavailable_Returns503WithStableCodeOnly()
    {
        var controller = Controller(Caller(UserA), new RejectingLoginHistorySearch(LoginHistoryCodes.Unavailable));

        var result = await controller.Get(null, null, null, null, null, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(StatusOf(result), Is.EqualTo(StatusCodes.Status503ServiceUnavailable));
            Assert.That(CodeOf(result), Is.EqualTo("login_history_unavailable"));
            Assert.That(controller.Response.Headers.CacheControl.ToString(), Is.EqualTo("no-store"));
        });
    }

    [Test]
    public async Task Get_WhenSearchSaysNotAuthenticated_Returns401()
    {
        var controller = Controller(Caller(UserA), new RejectingLoginHistorySearch(LoginHistoryCodes.NotAuthenticated));

        var result = await controller.Get(null, null, null, null, null, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(StatusOf(result), Is.EqualTo(StatusCodes.Status401Unauthorized));
            Assert.That(CodeOf(result), Is.EqualTo("unauthenticated"));
        });
    }

    private static LoginHistoryController Controller(CallerIdentity? caller, ILoginHistorySource source)
    {
        var search = new LoginHistoryService(source, new FixedTimeProvider(Now));
        return new LoginHistoryController(new FixedIdentityContext(caller), search)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };
    }

    private static LoginHistoryController Controller(CallerIdentity? caller, ISearchLoginHistoryUseCase search) =>
        new(new FixedIdentityContext(caller), search)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };

    private static RecordingLoginHistorySource Source() =>
        new(SyntheticLoginEvents.Source(
        [
            new LoginEvent(UserA.ToString("D"), Now.AddHours(-1), true, FullAddress),
            new LoginEvent(UserB.ToString("D"), Now.AddHours(-1), true, "198.51.100.7"),
        ]));

    private static CallerIdentity Caller(Guid userId) =>
        new(true, userId, AuthLevel.Active, SessionHandle);

    private static int? StatusOf(IActionResult result) => (result as IStatusCodeActionResult)?.StatusCode;

    private static string? CodeOf(IActionResult result) =>
        JsonSerializer.SerializeToElement(((ObjectResult)result).Value).GetProperty("code").GetString();
}
