using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Platform.Access.Middleware;
using Platform.Identity.Interfaces.Sessions;
using Platform.SessionSecurity.Contracts;
using Platform.SessionSecurity.Domain;

// IDN-22 TIM 09
namespace Platform.Api.Modules.SessionSecurity.LoginHistory;

/// <summary>
/// IDN-22: <c>GET /api/auth/login-history</c>, the caller's own login history.
/// SEC-01: there is no user parameter; the subject comes only from the server-side session
/// (<see cref="IIdentityContext"/>), so <c>?userId=</c> or <c>?subjectId=</c> are ignored.
/// ACC-05: gated by <see cref="LoginHistoryAccessActions.Read"/>. SEC-04: rate limited per client.
/// OPS-07: errors carry only a stable <c>code</c>, never a message or internal detail.
/// A missing, unknown, revoked or expired session, a blocked or archived account and an MFA-pending session get
/// the generic 401 from Access. The action is SessionBound but not IdentityOwned, so this route does not answer
/// <c>session_invalid</c> and does not clear the cookie; the frontend signs out on any 401.
/// Public because MVC does not discover internal controllers.
/// </summary>
[ApiController]
[Route("api/auth/login-history")]
public sealed class LoginHistoryController(IIdentityContext identity, ISearchLoginHistoryUseCase search)
    : ControllerBase
{
    internal const string UnauthenticatedCode = "unauthenticated";
    internal const string InvalidRequestCode = "invalid_request";
    internal const string InvalidTimeRangeCode = "invalid_time_range";
    internal const string RangeTooLargeCode = "range_too_large";
    internal const string InvalidPageCode = "invalid_page";
    internal const string InvalidPageSizeCode = "invalid_page_size";
    internal const string UnavailableCode = "login_history_unavailable";

    private const string NoStore = "no-store";

    [RequireAccess(LoginHistoryAccessActions.Read)]
    [EnableRateLimiting(LoginHistoryRateLimit.PolicyName)]
    [HttpGet]
    public async Task<IActionResult> Get(
        [FromQuery] string? from,
        [FromQuery] string? to,
        [FromQuery] string? outcome,
        [FromQuery] string? page,
        [FromQuery] string? pageSize,
        CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = NoStore;

        var caller = identity.Current;
        if (caller is not { IsAuthenticated: true, UserId: { } userId })
        {
            return Unauthorized(new { code = UnauthenticatedCode });
        }

        if (!LoginHistoryRequestParser.TryParse(from, to, outcome, page, pageSize, out var query))
        {
            return BadRequest(new { code = InvalidRequestCode });
        }

        var subject = new AuthenticatedSubject(userId.ToString("D"), true);
        var result = await search.SearchAsync(subject, query, cancellationToken);

        return result.Succeeded ? Ok(ToResponse(result)) : ToError(result.Code);
    }

    private static LoginHistoryResponse ToResponse(LoginHistoryResult result) =>
        new(
            result.Items
                .Select(item => new LoginHistoryResponseItem(
                    item.OccurredAt.UtcDateTime, item.Succeeded, item.MaskedSourceAddress))
                .ToArray(),
            result.Page,
            result.PageSize);

    // #323: every rejection arrives as a value and is mapped here; nothing is raised or intercepted. An unreadable
    // source is a 503 without detail (#326). Any other code, including Cancelled from the core, is a 400 with the
    // generic invalid_request code.
    private IActionResult ToError(string code) => code switch
    {
        LoginHistoryCodes.NotAuthenticated => Unauthorized(new { code = UnauthenticatedCode }),
        LoginHistoryCodes.InvalidTimeRange => BadRequest(new { code = InvalidTimeRangeCode }),
        LoginHistoryCodes.RangeTooLarge => BadRequest(new { code = RangeTooLargeCode }),
        LoginHistoryCodes.InvalidPage => BadRequest(new { code = InvalidPageCode }),
        LoginHistoryCodes.InvalidPageSize => BadRequest(new { code = InvalidPageSizeCode }),
        LoginHistoryCodes.Unavailable => StatusCode(StatusCodes.Status503ServiceUnavailable, new { code = UnavailableCode }),
        _ => BadRequest(new { code = InvalidRequestCode }),
    };
}
