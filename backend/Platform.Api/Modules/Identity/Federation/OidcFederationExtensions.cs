using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace Platform.Api.Modules.Identity.Federation;

/// <summary>
/// IDN-08: OpenID Connect login (authorization code + PKCE). Token validation, state, nonce and
/// PKCE are done by Microsoft.AspNetCore.Authentication.OpenIdConnect, not by our code.
/// This class only configures the handler; what happens after the provider answers is in <see cref="OidcLoginEvents"/>.
/// </summary>
public static class OidcFederationExtensions
{
    public const string Scheme = "Idn08Oidc";
    public const string ExternalCookieScheme = "Idn08External";
    public const string CallbackPath = "/api/auth/oidc/callback";

    public static bool AddOidcFederation(
        this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        var section = configuration.GetSection(OidcFederationOptions.Section);
        services.Configure<OidcFederationOptions>(section);

        var settings = section.Get<OidcFederationOptions>() ?? new OidcFederationOptions();
        if (!settings.Enabled)
            return false;

        // An invalid setting stops the start (allowed throw: configuration, AGENTS.md section 7).
        settings.Validate(environment.IsDevelopment());

        services.AddScoped<OidcLoginEvents>();

        // Outside Development the correlation and nonce cookies are always Secure (HTTPS is required by Validate).
        var protocolCookieSecurity = environment.IsDevelopment()
            ? CookieSecurePolicy.SameAsRequest
            : CookieSecurePolicy.Always;

        services.AddAuthentication()
            // Required by the remote handler as its sign-in scheme. The login is always completed in
            // OidcLoginEvents.TicketReceived (HandleResponse), so nothing is ever signed in with this cookie.
            .AddCookie(ExternalCookieScheme, cookie =>
            {
                cookie.Cookie.Name = "SecurityLab.External";
                cookie.Cookie.HttpOnly = true;
                cookie.Cookie.SecurePolicy = CookieSecurePolicy.Always;
                cookie.Cookie.SameSite = SameSiteMode.Lax;
                cookie.ExpireTimeSpan = TimeSpan.FromMinutes(5);
                cookie.SlidingExpiration = false;
            })
            .AddOpenIdConnect(Scheme, oidc =>
            {
                oidc.SignInScheme = ExternalCookieScheme;
                oidc.Authority = settings.Authority;
                oidc.ClientId = settings.ClientId;          // public client: no secret in config or Git
                oidc.RequireHttpsMetadata = settings.RequireHttpsMetadata;
                oidc.ResponseType = OpenIdConnectResponseType.Code;
                oidc.UsePkce = true;
                oidc.CallbackPath = CallbackPath;

                // The provider returns with a top-level GET redirect, so the Lax correlation and nonce cookies are
                // sent back. The default form_post needs SameSite=None, which browsers drop without Secure (plain
                // HTTP in local development) and the login then fails with "Correlation failed". Only the one-time
                // code is in the URL, and it is useless without the PKCE verifier.
                oidc.ResponseMode = OpenIdConnectResponseMode.Query;
                oidc.CorrelationCookie.SameSite = SameSiteMode.Lax;
                oidc.CorrelationCookie.SecurePolicy = protocolCookieSecurity;
                oidc.NonceCookie.SameSite = SameSiteMode.Lax;
                oidc.NonceCookie.SecurePolicy = protocolCookieSecurity;

                oidc.Scope.Clear();
                oidc.Scope.Add("openid");
                oidc.Scope.Add("email");

                oidc.MapInboundClaims = false;              // keep "sub", "email", "email_verified" as named
                oidc.GetClaimsFromUserInfoEndpoint = false; // the validated id_token is the only source
                oidc.SaveTokens = false;                    // provider tokens are never stored

                // Resolved from the request's services for every login, with its dependencies injected.
                oidc.EventsType = typeof(OidcLoginEvents);
            });

        return true;
    }
}