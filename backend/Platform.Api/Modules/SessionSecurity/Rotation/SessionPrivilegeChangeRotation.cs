using Microsoft.AspNetCore.Http;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Services.Sessions;
using Platform.SessionSecurity.Contracts;
using Platform.SessionSecurity.Domain;

// IDN-11 TIM 09
namespace Platform.Api.Modules.SessionSecurity.Rotation;

/// <summary>
/// IDN-11: default <see cref="ISessionPrivilegeChangeRotation"/>. Reads the token from the
/// request cookie and the subject from <see cref="IIdentityContext"/> — never from the request
/// body — and asks <see cref="IRotateSessionUseCase"/> to replace the session. A successful
/// rotation gets a fresh cookie with the absolute expiry carried over from the old session
/// (D6); a refused one gets its cookie deleted, so the caller can answer with a clean
/// <c>401 session_invalid</c>.
/// </summary>
internal sealed class SessionPrivilegeChangeRotation(
    IRotateSessionUseCase rotateSessionUseCase,
    IIdentityContext identityContext) : ISessionPrivilegeChangeRotation
{
    public async ValueTask<PrivilegeRotationResult> RotateCurrentSessionAsync(
        HttpContext httpContext,
        RotationTrigger trigger,
        SessionPrivilegeLevel newLevel,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(httpContext);

        var token = httpContext.Request.Cookies[SessionCookie.Name];
        var userId = identityContext.Current?.UserId;
        if (string.IsNullOrWhiteSpace(token) || userId is null)
        {
            return new PrivilegeRotationResult(false, SessionRotationCodes.InvalidRequest);
        }

        var request = new RotateSessionRequest(
            token, userId.Value.ToString("D"), trigger, newLevel, httpContext.TraceIdentifier);

        var result = await rotateSessionUseCase.RotateAsync(request, cancellationToken);
        if (result.Succeeded)
        {
            httpContext.Response.Cookies.Append(
                SessionCookie.Name, result.NewToken!, SessionCookie.Options(result.AbsoluteExpiresAt!.Value));
            return new PrivilegeRotationResult(true, result.Code);
        }

        httpContext.Response.Cookies.Delete(SessionCookie.Name, SessionCookie.Options(DateTimeOffset.UnixEpoch));
        return new PrivilegeRotationResult(false, result.Code);
    }
}
