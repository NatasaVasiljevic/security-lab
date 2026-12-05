using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.Options;
using Platform.Identity.Enums.Login;
using Platform.Identity.Interfaces.Failures;
using Platform.Identity.Interfaces.Federation;
using Platform.Identity.Models.Login;
using Platform.Identity.Services.Audit;
using Platform.Identity.Services.Sessions;

namespace Platform.Api.Modules.Identity.Federation;

/// <summary>
/// IDN-08: handles the provider's validated or refused OIDC response.
/// Constructor dependencies allow independent testing of each event.
/// Resolved per request through OpenIdConnectOptions.EventsType.
/// Expected login failures produce a configured redirect without
/// exposing technical details or sensitive data to the client.
/// </summary>
public sealed class OidcLoginEvents(
    IOptions<OidcFederationOptions> options,
    IFederatedLoginService login,
    IdentityAuditProducer audit,
    IDatabaseFailureDetector failures,
    ILogger<OidcLoginEvents> logger) : OpenIdConnectEvents
{
    private readonly OidcFederationOptions _settings = options.Value;

    /// <summary>
    /// Uses the fixed callback address from configuration.
    /// The same address is used later for the code exchange.
    /// </summary>
    public override Task RedirectToIdentityProvider(
        RedirectContext context)
    {
        context.ProtocolMessage.RedirectUri =
            _settings.Url(OidcFederationExtensions.CallbackPath);

        return Task.CompletedTask;
    }

    public override async Task TicketReceived(
        TicketReceivedContext context)
    {
        // The login is completed here.
        // The external cookie scheme must never sign anybody in.
        context.HandleResponse();

        var http = context.HttpContext;

        if (context.Principal is null)
        {
            await FailAsync(
                http,
                "oidc_invalid_identity");

            return;
        }

        LoginResult result;

        try
        {
            result = await login.ExecuteAsync(
                context.Principal,
                http.TraceIdentifier,
                http.RequestAborted);
        }
        catch (Exception ex)  when (failures.IsDatabaseFailure(ex))
        {
            // Defence in depth: expected database failures should
            // not escape from the OIDC callback.
            LogDatabaseFailure(
                http,
                "federated_login",
                ex);

            await FailAsync(
                http,
                "oidc_callback_unavailable");

            return;
        }

        if (result.Outcome == LoginOutcome.Success &&
            result.Session is { } session)
        {
            // Same cookie as password login (IDN-02).
            // The session token never appears in a URL or body.
            http.Response.Cookies.Append(
                SessionCookie.Name,
                session.Token,
                SessionCookie.Options(session.ExpiresAt));

            // A MfaPending session also gets the cookie: the MFA endpoints
            // need it. The path only tells the login page which screen to open.
            Redirect(
                http,
                SuccessPathFor(result));

            return;
        }

        if (result.Outcome == LoginOutcome.Success)
        {
            // An inconsistent success result must not issue a cookie.
            logger.LogError(
                "OIDC login returned success without a session. Correlation: {CorrelationId}",
                http.TraceIdentifier);

            await FailAsync(
                http,
                "oidc_invalid_session_result");

            return;
        }

        Redirect(
            http,
            _settings.FailureRedirect);
    }

    public override async Task AccessDenied(
        AccessDeniedContext context)
    {
        // The user denied authorization at the provider.
        context.HandleResponse();

        var http = context.HttpContext;

        logger.LogWarning(
            "OIDC authorization was denied by the identity provider. Correlation: {CorrelationId}",
            http.TraceIdentifier);

        await FailAsync(
            http,
            "oidc_access_denied");
    }

    public override async Task RemoteFailure(
        RemoteFailureContext context)
    {
        // Invalid state, nonce, signature or authorization code.
        // Only the exception type is logged, never its contents.
        context.HandleResponse();

        var http = context.HttpContext;

        logger.LogWarning(
            "OIDC login failed. Failure type: {FailureType}; correlation: {CorrelationId}",
            context.Failure?.GetType().Name,
            http.TraceIdentifier);

        await FailAsync(
            http,
            "oidc_remote_failure");
    }

    /// <summary>
    /// Attempts to audit the refused login and returns
    /// the configured generic failure redirect.
    /// Expected database failures during auditing are handled
    /// without exposing sensitive information.
    /// </summary>
    private async Task FailAsync(
        HttpContext http,
        string reasonCode)
    {
        try
        {
            var auditResult = await audit.LoginFailedAsync(
                reasonCode,
                http.TraceIdentifier,
                null,
                cancellationToken: CancellationToken.None);

            if (!auditResult.IsRecorded)
            {
                logger.LogWarning(
                    "OIDC login failure could not be audited. Reason: {ReasonCode}; correlation: {CorrelationId}",
                    reasonCode,
                    http.TraceIdentifier);
            }
        }
        catch (Exception ex)  when (failures.IsDatabaseFailure(ex))
        {
            LogDatabaseFailure(
                http,
                "failure_audit",
                ex);
        }

        Redirect(
            http,
            _settings.FailureRedirect);
    }

    /// <summary>
    /// Logs infrastructure failures without exception messages,
    /// credentials, external identity claims or session tokens.
    /// </summary>
    private void LogDatabaseFailure(
        HttpContext http,
        string operation,
        Exception exception)
    {
        logger.LogError(
            "OIDC database operation failed. Operation: {Operation}; failure type: {FailureType}; correlation: {CorrelationId}",
            operation,
            exception.GetType().Name,
            http.TraceIdentifier);
    }

    /// <summary>
    /// IDN-06 / US-19: picks the page after a successful login.
    /// Enrollment is checked first, because MfaRequired is also true
    /// when the account must enroll (the session is MfaPending in both cases).
    /// Exactly one hint is sent; the MFA endpoints still accept only a
    /// MfaPending session, so the hint cannot skip the second factor.
    /// </summary>
    private string SuccessPathFor(LoginResult result)
    {
        if (result.MfaEnrollmentRequired)
            return _settings.MfaEnrollRedirect;

        if (result.MfaRequired)
            return _settings.MfaVerifyRedirect;

        return _settings.SuccessRedirect;
    }

    /// <summary>
    /// Redirects to the configured frontend origin using
    /// a validated local path.
    /// </summary>
    private void Redirect(
        HttpContext http,
        string path)
    {
        http.Response.Headers.CacheControl = "no-store";

        http.Response.Redirect(
            _settings.Url(path));
    }
}