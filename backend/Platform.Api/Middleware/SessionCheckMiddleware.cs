using Microsoft.AspNetCore.Authorization;
using Platform.Access.Middleware;
using Platform.Api.Modules.LabLocalization;
using Platform.Api.Services.Identity;
using Platform.Identity.Services.Sessions;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Models.Sessions;

namespace Platform.Api.Middleware;

public class SessionCheckMiddleware
{
    public const string SessionItemKey = SessionHttpContextItems.Session;
    public const string InvalidSessionCode = "session_invalid";

    private readonly RequestDelegate _next;
    public SessionCheckMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task Invoke(HttpContext context, ISessionManager sessionManager)
    {
        string? token = context.Request.Cookies[SessionCookie.Name];
        var endpoint = context.GetEndpoint();

        if(endpoint != null)
        {
            var allowAnonymous = endpoint.Metadata.GetMetadata<AllowAnonymousAttribute>();

            if(allowAnonymous != null)
            {
                await _next(context);
                return;
            }
        }

        if(endpoint == null)
        {
            await _next(context);
            return;
        }

        // Development-only routes of other modules that authenticate callers themselves or are anonymous demos:
        // /api/laboratories and its /api/labs alias (LAB-01 test header), /api/kt1 (ACC-04/ADM-08 synthetic KT1 cookie)
        // /api/access/demo-deny (Access default-deny demo), and /api/courses with /api/materials (Team 21 test header).
        // IDN-07: the bypass applies only to requests without a session cookie. A request that presents one is
        // validated like any other, so a revoked or expired session is refused here too, never silently accepted.
        if (string.IsNullOrEmpty(token)
            && context.RequestServices is not null
            && context.RequestServices.GetService<IHostEnvironment>()?.IsDevelopment() == true
            && ((context.Request.Path.StartsWithSegments("/api/laboratories")
                // LAB-07: sadržaj i prevodi traže pravu sesiju (LabCaller), i u Developmentu.
                && endpoint.Metadata.GetMetadata<IAccessRequirementMetadata>()?.Action != LabLocalizationActions.Entry)
                || (context.Request.Path.StartsWithSegments("/api/labs")
                && context.Request.Path.Value?.TrimEnd('/').EndsWith("/student-view", StringComparison.OrdinalIgnoreCase) != true
                // AUT-07: pregled pre objave takođe traži pravu sesiju (LabCaller), i u Developmentu.
                && context.Request.Path.Value?.TrimEnd('/').EndsWith("/preview", StringComparison.OrdinalIgnoreCase) != true)
                || context.Request.Path.StartsWithSegments("/api/kt1")
                || context.Request.Path.StartsWithSegments("/api/courses")
                || context.Request.Path.StartsWithSegments("/api/materials")
                || context.Request.Path.StartsWithSegments("/api/access/demo-deny")))
        {
            await _next(context);
            return;
        }

        if (string.IsNullOrEmpty(token))
        {
            context.Response.StatusCode = 401;
            await WriteInvalidSessionResponse(context, clearCookie: false);
            return;
        }

        // IDN-07 / ACC-05: Identity routes are checked ahead of Access (see Program.cs); the later pass
        // reuses that result instead of validating, and touching, the same session twice.
        if (context.Items[SessionItemKey] is ValidateSession)
        {
            await _next(context);
            return;
        }

        ValidateSession? validate = await sessionManager.ValidateAsync(token, context.RequestAborted);

        if (validate == null)
        {
            context.Response.StatusCode = 401;
            await WriteInvalidSessionResponse(context, clearCookie: true);
            return;
        }

        context.Items[SessionItemKey] = validate;
        await _next(context);
    }

    // IDN-07: the client gets a stable code to send the user to the login page,
    // and the rejected cookie is removed so no tab sends it again.
    private static async Task WriteInvalidSessionResponse(HttpContext context, bool clearCookie)
    {
        context.Response.Headers.CacheControl = "no-store";

        if (clearCookie)
            context.Response.Cookies.Delete(SessionCookie.Name, SessionCookie.Options(DateTimeOffset.UnixEpoch));

        await context.Response.WriteAsJsonAsync(new { code = InvalidSessionCode });
    }
}
