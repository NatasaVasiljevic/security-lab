namespace Platform.Api.Modules.Identity.Federation;

/// <summary>
/// IDN-08 settings, section "Oidc".
/// Disabled by default, so other teams need no identity provider.
/// Invalid or insecure configuration is rejected during startup.
/// </summary>
public sealed class OidcFederationOptions
{
    public const string Section = "Oidc";

    public bool Enabled { get; set; }

    public string? Authority { get; set; }

    public string? ClientId { get; set; }

    public bool RequireHttpsMetadata { get; set; } = true;

    public string? PublicOrigin { get; set; }

    public string SuccessRedirect { get; set; } = "/";

    public string FailureRedirect { get; set; } =
        "/login?oidc=failed";

    /// <summary>
    /// IDN-06 / IDN-08: MfaPending session of an account that already has MFA.
    /// The login page reads ?mfa=verify and opens the code form.
    /// The value only selects a screen; the MFA endpoints accept only a MfaPending session.
    /// </summary>
    public string MfaVerifyRedirect { get; set; } =
        "/login?mfa=verify";

    /// <summary>
    /// US-19 / IDN-08: MfaPending session whose role requires MFA while the account has none.
    /// The login page reads ?mfa=enroll and opens the required enrollment.
    /// </summary>
    public string MfaEnrollRedirect { get; set; } =
        "/login?mfa=enroll";

    internal string Url(string path) =>
        PublicOrigin!.TrimEnd('/') + path;

    /// <summary>
    /// Rejects invalid or insecure startup configuration.
    /// HTTP is permitted only under the appropriate
    /// Development settings.
    /// </summary>
    internal void Validate(bool isDevelopment)
    {
        if (!HasValidAddressText(Authority) ||
            !Uri.TryCreate(
                Authority,
                UriKind.Absolute,
                out var authority) ||
            !IsHttpAddress(authority) ||
            string.IsNullOrEmpty(authority.Host) ||
            !string.IsNullOrEmpty(authority.UserInfo) ||
            !string.IsNullOrEmpty(authority.Query) ||
            !string.IsNullOrEmpty(authority.Fragment))
        {
            throw new InvalidOperationException(
                "Oidc:Authority must be a valid absolute HTTP or HTTPS URL.");
        }

        if (RequireHttpsMetadata &&
            authority.Scheme != Uri.UriSchemeHttps)
        {
            throw new InvalidOperationException(
                "Oidc:Authority must use HTTPS.");
        }

        if (!RequireHttpsMetadata && !isDevelopment)
        {
            throw new InvalidOperationException(
                "Oidc:RequireHttpsMetadata can be false only in Development.");
        }

        if (!HasValidAddressText(PublicOrigin) ||
            !Uri.TryCreate(
                PublicOrigin,
                UriKind.Absolute,
                out var origin) ||
            !IsHttpAddress(origin) ||
            string.IsNullOrEmpty(origin.Host) ||
            !string.IsNullOrEmpty(origin.UserInfo) ||
            origin.AbsolutePath != "/" ||
            !string.IsNullOrEmpty(origin.Query) ||
            !string.IsNullOrEmpty(origin.Fragment))
        {
            throw new InvalidOperationException(
                "Oidc:PublicOrigin must be a valid HTTP or HTTPS origin.");
        }

        if (origin.Scheme != Uri.UriSchemeHttps &&
            !isDevelopment)
        {
            throw new InvalidOperationException(
                "Oidc:PublicOrigin must use HTTPS.");
        }

        if (string.IsNullOrWhiteSpace(ClientId))
        {
            throw new InvalidOperationException(
                "Oidc:ClientId is required.");
        }

        if (!IsLocalPath(SuccessRedirect) ||
            !IsLocalPath(FailureRedirect) ||
            !IsLocalPath(MfaVerifyRedirect) ||
            !IsLocalPath(MfaEnrollRedirect))
        {
            throw new InvalidOperationException(
                "Oidc redirects must be local paths.");
        }
    }

    /// <summary>
    /// Rejects empty addresses, whitespace, control characters
    /// and backslashes before URI parsing.
    /// The original configuration must not rely on implicit
    /// normalization by the URI parser.
    /// </summary>
    private static bool HasValidAddressText(string? value) =>
        !string.IsNullOrWhiteSpace(value) &&
        !value.Any(char.IsWhiteSpace) &&
        !value.Any(char.IsControl) &&
        !value.Contains('\\');

    private static bool IsHttpAddress(Uri uri) =>
        uri.Scheme == Uri.UriSchemeHttp ||
        uri.Scheme == Uri.UriSchemeHttps;

    /// <summary>
    /// Accepts only local redirect paths without control
    /// characters or backslashes.
    /// </summary>
    private static bool IsLocalPath(string? path) =>
        !string.IsNullOrEmpty(path) &&
        path[0] == '/' &&
        !path.Any(char.IsControl) &&
        !path.Contains('\\') &&
        (path.Length == 1 || path[1] != '/');
}