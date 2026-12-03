using Microsoft.AspNetCore.Antiforgery;
using Platform.Api.Services.Identity;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Services.Sessions;
using Platform.SessionSecurity.Contracts;
using Platform.SessionSecurity.Domain;

// IDN-11 TIM 09
namespace Platform.Api.Modules.SessionSecurity.Rotation;

/// <summary>
/// IDN-11: default <see cref="ISessionPrivilegeChangeRotation"/>. Reads the token from the
/// request cookie and the subject from <see cref="IIdentityContext"/>, never from the request
/// body, and asks <see cref="IRotateSessionUseCase"/> to replace the session. A successful
/// rotation gets a fresh cookie with the absolute expiry of the old session (D6) and a CSRF token
/// bound to the new session (US-15); a refused one gets its cookie deleted, so the caller can
/// answer with a generic <c>401 session_invalid</c>. Its own failures are results (#323).
/// </summary>
internal sealed class SessionPrivilegeChangeRotation(
    IRotateSessionUseCase rotateSessionUseCase,
    IIdentityContext identityContext,
    IAntiforgery antiforgery) : ISessionPrivilegeChangeRotation
{
    public async ValueTask<PrivilegeRotationResult> RotateCurrentSessionAsync(
        HttpContext httpContext,
        RotationTrigger trigger,
        SessionPrivilegeLevel newLevel,
        CancellationToken cancellationToken = default)
    {
        var token = httpContext.Request.Cookies[SessionCookie.Name];
        if (string.IsNullOrWhiteSpace(token) || identityContext.Current?.UserId is not { } userId)
        {
            return new PrivilegeRotationResult(false, SessionRotationCodes.InvalidRequest);
        }

        var request = new RotateSessionRequest(
            token, userId.ToString("D"), trigger, newLevel, httpContext.TraceIdentifier);

        var result = await rotateSessionUseCase.RotateAsync(request, cancellationToken);
        if (result is { Succeeded: true, NewToken: { } newToken, AbsoluteExpiresAt: { } absoluteExpiresAt })
        {
            httpContext.Response.Cookies.Append(SessionCookie.Name, newToken, SessionCookie.Options(absoluteExpiresAt));
            // US-15: the CSRF token is bound to the session, so the one of the old session stops working now.
            httpContext.Items[CsrfSessionBinding.SessionOverrideKey] = newToken;
            CsrfToken.Issue(httpContext, antiforgery);
            return new PrivilegeRotationResult(true, result.Code);
        }

        httpContext.Response.Cookies.Delete(SessionCookie.Name, SessionCookie.Options(DateTimeOffset.UnixEpoch));
        CsrfToken.Clear(httpContext.Response);
        return new PrivilegeRotationResult(false, result.Code);
    }
}
