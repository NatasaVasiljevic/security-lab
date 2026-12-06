using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Platform.Access.Middleware;
using Platform.Api.Contracts.Identity;
using Platform.Api.Middleware;
using Platform.Api.Modules.Identity.RateLimiting;
using Platform.Api.Security.IdentityAccess;
using Platform.Identity.Enums;
using Platform.Identity.Enums.PasswordReset;
using Platform.Identity.Interfaces.Credentials;
using Platform.Identity.Interfaces.PasswordReset;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Models.Credentials;
using Platform.Identity.Models.PasswordReset;
using Platform.Identity.Services.Csrf;
using Platform.Identity.Services.Sessions;
using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.Extensions.Options;

namespace Platform.Api.Controllers.Identity;

[ApiController]
[Route("api/auth")]
[ResponseCache(
    NoStore = true,
    Location = ResponseCacheLocation.None)]
public sealed class PasswordController(
    IPasswordResetRequestService resetRequestService,
    IPasswordResetCompletionService resetCompletionService,
    IPasswordChangeService passwordChangeService,
    IIdentityContext identity,
    PasswordChangeAccountRateLimiter accountRateLimiter,
    IOptions<IdentityRateLimitOptions> rateLimitOptions)
    : ControllerBase
{
    [AllowAnonymous]
    [RequireAccess(IdentityAccessActions.PasswordResetRequest)]
    [EnableRateLimiting(RateLimitPolicies.PasswordReset)]
    [HttpPost("password-reset/request")]
    public async Task<IActionResult> RequestPasswordReset(
        [FromBody] PasswordResetRequest request,
        CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";

        PasswordResetRequestResult result =
            await resetRequestService.RequestAsync(
                request.Email,
                ct);

        if (!result.IsAccepted)
        {
            return BadRequest(new
            {
                code = "invalid_email"
            });
        }

        return Accepted(new
        {
            message = PasswordResetRequestResult.Accepted().Message
        });
    }

    [AllowAnonymous]
    [RequireAccess(IdentityAccessActions.PasswordResetComplete)]
    [EnableRateLimiting(RateLimitPolicies.PasswordReset)]
    [HttpPost("password-reset/complete")]
    public async Task<IActionResult> CompletePasswordReset(
        [FromBody] PasswordResetCompletionRequest request,
        CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";

        PasswordResetCompletionResult result =
            await resetCompletionService.CompleteAsync(
                request.Token,
                request.NewPassword,
                ct);

        return result.Outcome switch
        {
            PasswordResetCompletionOutcome.Completed =>
                NoContent(),

            PasswordResetCompletionOutcome.Rejected =>
                BadRequest(new
                {
                    code = "invalid_reset_token"
                }),

            PasswordResetCompletionOutcome.InvalidPassword =>
                BadRequest(new
                {
                    code = "invalid_new_password"
                }),

            _ => StatusCode(
                StatusCodes.Status503ServiceUnavailable,
                new
                {
                    code = "password_reset_unavailable"
                })
        };
    }

    [RequireAccess(IdentityAccessActions.PasswordChange)]
    [EnableRateLimiting(RateLimitPolicies.PasswordChange)]
    [HttpPost("password-change")]
    public async Task<IActionResult> ChangePassword(
        [FromBody] PasswordChangeRequest request,
        CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";

        if (identity.Current is not
            {
                IsAuthenticated: true,
                Level: AuthLevel.Active,
                UserId: Guid userId,
            CurrentSessionHandle: Guid sessionHandle
            } ||
            userId == Guid.Empty ||
            sessionHandle == Guid.Empty)
        {
            return Unauthorized(new
            {
                code = SessionCheckMiddleware.InvalidSessionCode
            });
        }
        using RateLimitLease lease =
            accountRateLimiter.Acquire(userId);

        if (!lease.IsAcquired)
        {
            int retryAfterSeconds =
                lease.TryGetMetadata(
                    MetadataName.RetryAfter,
                    out TimeSpan retryAfter)
                    ? Math.Max(
                        1,
                        (int)Math.Ceiling(
                            retryAfter.TotalSeconds))
                    : rateLimitOptions.Value
                        .PasswordChangePerAccount.WindowSeconds;

            Response.Headers.RetryAfter =
                retryAfterSeconds.ToString(
                    CultureInfo.InvariantCulture);

            Response.Headers["X-Correlation-ID"] =
                HttpContext.TraceIdentifier;

            return StatusCode(
                StatusCodes.Status429TooManyRequests,
                new
                {
                    code = "rate_limited",
                    message = "Previse pokusaja. Pokusajte ponovo kasnije."
                });
        }

        PasswordChangeResult result =
            await passwordChangeService.ChangePasswordForSessionAsync(
                userId,
                sessionHandle,
                request.CurrentPassword,
                request.NewPassword,
                ct);

        switch (result.Outcome)
        {
            case PasswordChangeOutcome.Success:
                ClearAuthenticationCookies();
                return NoContent();

            case PasswordChangeOutcome.NotAuthenticated:
                ClearAuthenticationCookies();

                return Unauthorized(new
                {
                    code = SessionCheckMiddleware.InvalidSessionCode
                });

            case PasswordChangeOutcome.InvalidCurrentPassword:
                return Unauthorized(new
                {
                    code = "invalid_current_password"
                });

            case PasswordChangeOutcome.InvalidNewPassword:
                return BadRequest(new
                {
                    code = "invalid_new_password"
                });

            default:
                return StatusCode(
                    StatusCodes.Status503ServiceUnavailable,
                    new
                    {
                        code = "password_change_unavailable"
                    });
        }
    }

    private void ClearAuthenticationCookies()
    {
        Response.Cookies.Delete(
            SessionCookie.Name,
            SessionCookie.Options(DateTimeOffset.UnixEpoch));

        CsrfToken.Clear(Response);
    }
}