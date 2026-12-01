using System.Data.Common;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Platform.Api.Enums.Identity;
using Platform.Api.Interfaces.Identity;
using Platform.Api.Models.Identity;
using Platform.Identity.Services.Audit;
using Platform.Identity.Services.Sessions;

namespace Platform.Api.Modules.Identity.Federation;

/// <summary>
/// IDN-08: what happens after the OIDC handler has validated (or refused) the provider's answer.
/// One class with constructor dependencies instead of static handlers that look services up (SRP, DIP), so every
/// path can be unit tested. Resolved per request through <c>OpenIdConnectOptions.EventsType</c>.
/// Every path ends with a fixed redirect from configuration and <c>Cache-Control: no-store</c>; the client never
/// learns why a login was refused (the reason is only in the Audit record).
/// </summary>
public sealed class OidcLoginEvents(
    IOptions<OidcFederationOptions> options,
    IFederatedLoginService login,
    IdentityAuditProducer audit,
    ILogger<OidcLoginEvents> logger) : OpenIdConnectEvents
{
    private readonly OidcFederationOptions _settings = options.Value;

    /// <summary>Fixed callback address from configuration; the same value is used later for the code exchange.</summary>
    public override Task RedirectToIdentityProvider(RedirectContext context)
    {
        context.ProtocolMessage.RedirectUri = _settings.Url(OidcFederationExtensions.CallbackPath);
        return Task.CompletedTask;
    }

    public override async Task TicketReceived(TicketReceivedContext context)
    {
        // The login is always completed here, so the external cookie scheme never signs anybody in.
        context.HandleResponse();
        var http = context.HttpContext;

        if (context.Principal is null)
        {
            await FailAsync(http, "oidc_invalid_identity");
            return;
        }

        LoginResult result;
        try
        {
            result = await login.ExecuteAsync(context.Principal, http.TraceIdentifier, http.RequestAborted);
        }
        catch (Exception ex) when (ex is DbException or DbUpdateException)
        {
            // Last line of defence: the services below answer Unavailable themselves, but a database failure
            // must never turn into an unhandled exception in the middle of the callback.
            logger.LogError(ex, "OIDC login could not be completed: the database failed.");
            Redirect(http, _settings.FailureRedirect);
            return;
        }

        if (result.Outcome == LoginOutcome.Success && result.Session is { } session)
        {
            // Same cookie as password login (IDN-02); the token never appears in a URL or body.
            http.Response.Cookies.Append(SessionCookie.Name, session.Token, SessionCookie.Options(session.ExpiresAt));
            Redirect(http, _settings.SuccessRedirect);
            return;
        }

        Redirect(http, _settings.FailureRedirect);
    }

    public override async Task AccessDenied(AccessDeniedContext context)
    {
        // The user pressed "cancel" at the provider.
        context.HandleResponse();
        logger.LogWarning("OIDC authorization was denied by the identity provider");
        await FailAsync(context.HttpContext, "oidc_access_denied");
    }

    public override async Task RemoteFailure(RemoteFailureContext context)
    {
        // Bad state, nonce, signature, an expired code... Only the exception type is logged, never tokens.
        context.HandleResponse();
        logger.LogWarning("OIDC login failed: {FailureType}", context.Failure?.GetType().Name);
        await FailAsync(context.HttpContext, "oidc_remote_failure");
    }

    // IdentityAuditProducer never throws for a writer failure (it answers Unavailable), so the redirect always runs.
    private async Task FailAsync(HttpContext http, string reasonCode)
    {
        await audit.LoginFailedAsync(reasonCode, http.TraceIdentifier, null, cancellationToken: CancellationToken.None);
        Redirect(http, _settings.FailureRedirect);
    }

    // Absolute address on the frontend origin from configuration; the path is a validated local path (no open redirect).
    private void Redirect(HttpContext http, string path)
    {
        http.Response.Headers.CacheControl = "no-store";
        http.Response.Redirect(_settings.Url(path));
    }
}