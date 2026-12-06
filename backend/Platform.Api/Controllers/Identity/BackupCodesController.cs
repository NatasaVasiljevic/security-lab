using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using Platform.Access.Middleware;
using Platform.Api.Contracts.Identity;
using Platform.Api.Middleware;
using Platform.Api.Modules.Identity.RateLimiting;
using Platform.Api.Security.IdentityAccess;
using Platform.Identity.Enums;
using Platform.Identity.Enums.Mfa;
using Platform.Identity.Interfaces.Mfa;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Models.Mfa;
using Platform.Identity.Models.Sessions;
using Platform.Identity.Services.Csrf;
using Platform.Identity.Services.Sessions;

namespace Platform.Api.Controllers.Identity;

[ApiController]
[Route("api/auth/mfa/backup-codes")]
[ResponseCache(
    NoStore = true,
    Location = ResponseCacheLocation.None)]
public sealed class BackupCodesController(
    IAuthenticatedBackupCodeGenerationService generationService,
    IBackupCodeMfaVerificationService verificationService,
    IIdentityContext identity,
    IAntiforgery antiforgery,
    BackupCodeGenerationAccountRateLimiter accountRateLimiter,
    IOptions<IdentityRateLimitOptions> rateLimitOptions)
    : ControllerBase
{
    [RequireAccess(IdentityAccessActions.BackupCodeGenerate)]
    [EnableRateLimiting(RateLimitPolicies.BackupCodeGenerate)]
    [HttpPost("generate")]
    public async Task<IActionResult> Generate(
        [FromBody] BackupCodeGenerationRequest request,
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
            return SessionInvalid();
        }

        using RateLimitLease lease =
            accountRateLimiter.Acquire(userId);

        if (!lease.IsAcquired)
        {
            return RateLimited(lease);
        }

        BackupCodeGenerationResult result =
            await generationService.GenerateAsync(
                Request.Cookies[SessionCookie.Name],
                request.CurrentPassword,
                HttpContext.TraceIdentifier,
                ct);

        switch (result.Outcome)
        {
            case BackupCodeGenerationOutcome.Generated:
                if (result.Session is not { } session ||
                    string.IsNullOrWhiteSpace(session.Token))
                {
                    return Unavailable();
                }

                IssueSessionCookies(
                    session.Token,
                    session.ExpiresAt);

                return Ok(
                    new BackupCodeGenerationResponse(
                        result.Codes));

            case BackupCodeGenerationOutcome.Rejected:
                return Unauthorized(new
                {
                    code = "invalid_mfa"
                });

            default:
                return Unavailable();
        }
    }

    [RequireAccess(IdentityAccessActions.BackupCodeVerify)]
    [EnableRateLimiting(RateLimitPolicies.MfaVerify)]
    [HttpPost("verify")]
    public async Task<IActionResult> Verify(
        [FromBody] MfaVerifyRequest request,
        CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";

        (MfaOutcome outcome, IssuedSession? session) =
            await verificationService.VerifyAsync(
                Request.Cookies[SessionCookie.Name],
                request.Code,
                HttpContext.TraceIdentifier,
                ct);

        switch (outcome)
        {
            case MfaOutcome.Success:
                if (session is not { } active ||
                    string.IsNullOrWhiteSpace(active.Token))
                {
                    return Unavailable();
                }

                IssueSessionCookies(
                    active.Token,
                    active.ExpiresAt);

                return Ok();

            case MfaOutcome.InvalidRequest:
                return BadRequest(new
                {
                    code = "invalid_request"
                });

            case MfaOutcome.SessionInvalid:
                return SessionInvalid();

            case MfaOutcome.Unavailable:
            case MfaOutcome.SessionRotationFailed:
                return Unavailable();

            default:
                return Unauthorized(new
                {
                    code = "invalid_mfa"
                });
        }
    }

    private void IssueSessionCookies(
        string token,
        DateTimeOffset expiresAt)
    {
        Response.Cookies.Append(
            SessionCookie.Name,
            token,
            SessionCookie.Options(expiresAt));

        HttpContext.Items[
            CsrfSessionBinding.SessionOverrideKey] = token;

        CsrfToken.Issue(HttpContext, antiforgery);
    }

    private UnauthorizedObjectResult SessionInvalid()
    {
        Response.Cookies.Delete(
            SessionCookie.Name,
            SessionCookie.Options(DateTimeOffset.UnixEpoch));

        CsrfToken.Clear(Response);

        return Unauthorized(new
        {
            code = SessionCheckMiddleware.InvalidSessionCode
        });
    }

    private ObjectResult Unavailable()
    {
        return StatusCode(
            StatusCodes.Status503ServiceUnavailable,
            new
            {
                code = "mfa_unavailable"
            });
    }

    private ObjectResult RateLimited(RateLimitLease lease)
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
                    .BackupCodeGeneratePerAccount.WindowSeconds;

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
}