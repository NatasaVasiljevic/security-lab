using Platform.Api.Modules.Identity.Federation;

namespace Platform.Identity.Tests.Options;

/// <summary>
/// IDN-08: verifies startup configuration validation,
/// secure OIDC addresses and local redirect paths.
/// </summary>
[TestFixture]
[Category("IDN-08")]
public sealed class OidcFederationOptionsTests
{
    [Test]
    public void Validate_ValidProductionConfiguration_AcceptsSettings()
    {
        // Arrange
        var options = ValidOptions();

        // Act & Assert
        Assert.DoesNotThrow(
            () => options.Validate(isDevelopment: false));
    }

    [Test]
    public void Validate_ValidDevelopmentConfiguration_AcceptsHttp()
    {
        // Arrange
        var options = ValidOptions();

        options.Authority =
            "http://localhost:8081/realms/security-lab";

        options.PublicOrigin = "http://localhost:5173";
        options.RequireHttpsMetadata = false;

        // Act & Assert
        Assert.DoesNotThrow(
            () => options.Validate(isDevelopment: true));
    }

    // ---------- Authority validation ----------

    [TestCase(null)]
    [TestCase("")]
    [TestCase("invalid-url")]
    [TestCase("ftp://idp.example.test")]
    [TestCase("https://idp.example.test#fragment")]
    [TestCase("https://idp.example.test?query=value")]
    [TestCase("https://user:password@idp.example.test")]
    [TestCase(" https://idp.example.test")]
    [TestCase("https://idp.example.test ")]
    [TestCase("https://idp.example.test\t")]
    [TestCase("https://idp.example.test\r\n")]
    [TestCase("https://idp.example.test\\")]
    public void Validate_InvalidAuthority_RejectsConfiguration(
        string? authority)
    {
        // Arrange
        var options = ValidOptions();
        options.Authority = authority;

        // Act & Assert
        Assert.Throws<InvalidOperationException>(
            () => options.Validate(isDevelopment: true));
    }

    [Test]
    public void Validate_HttpAuthorityWithHttpsRequired_RejectsConfiguration()
    {
        // Arrange
        var options = ValidOptions();

        options.Authority = "http://idp.example.test";

        // Act & Assert
        Assert.Throws<InvalidOperationException>(
            () => options.Validate(isDevelopment: false));
    }

    [Test]
    public void Validate_DisabledHttpsMetadataInProduction_RejectsConfiguration()
    {
        // Arrange
        var options = ValidOptions();

        options.RequireHttpsMetadata = false;

        // Act & Assert
        Assert.Throws<InvalidOperationException>(
            () => options.Validate(isDevelopment: false));
    }

    // ---------- Public origin validation ----------

    [TestCase(null)]
    [TestCase("")]
    [TestCase("invalid-url")]
    [TestCase("ftp://lab.example.test")]
    [TestCase("https://lab.example.test/path")]
    [TestCase("https://lab.example.test?query=value")]
    [TestCase("https://lab.example.test#fragment")]
    [TestCase("https://user:password@lab.example.test")]
    [TestCase(" https://lab.example.test")]
    [TestCase("https://lab.example.test ")]
    [TestCase("https://lab.example.test\t")]
    [TestCase("https://lab.example.test\r\n")]
    [TestCase("https://lab.example.test\\")]
    public void Validate_InvalidPublicOrigin_RejectsConfiguration(
        string? origin)
    {
        // Arrange
        var options = ValidOptions();

        options.PublicOrigin = origin;

        // Act & Assert
        Assert.Throws<InvalidOperationException>(
            () => options.Validate(isDevelopment: true));
    }

    [Test]
    public void Validate_HttpPublicOriginInProduction_RejectsConfiguration()
    {
        // Arrange
        var options = ValidOptions();

        options.PublicOrigin = "http://lab.example.test";

        // Act & Assert
        Assert.Throws<InvalidOperationException>(
            () => options.Validate(isDevelopment: false));
    }

    // ---------- Client ID validation ----------

    [TestCase(null)]
    [TestCase("")]
    [TestCase("   ")]
    public void Validate_MissingClientId_RejectsConfiguration(
        string? clientId)
    {
        // Arrange
        var options = ValidOptions();

        options.ClientId = clientId;

        // Act & Assert
        Assert.Throws<InvalidOperationException>(
            () => options.Validate(isDevelopment: false));
    }

    // ---------- Redirect validation ----------

    [TestCase("")]
    [TestCase("login")]
    [TestCase("//evil.example.test")]
    [TestCase("https://evil.example.test")]
    [TestCase("/\\evil.example.test")]
    [TestCase("/login\\test")]
    [TestCase("/login\r\n")]
    public void Validate_UnsafeSuccessRedirect_RejectsConfiguration(
        string redirect)
    {
        // Arrange
        var options = ValidOptions();

        options.SuccessRedirect = redirect;

        // Act & Assert
        Assert.Throws<InvalidOperationException>(
            () => options.Validate(isDevelopment: false));
    }

    [TestCase("")]
    [TestCase("login")]
    [TestCase("//evil.example.test")]
    [TestCase("https://evil.example.test")]
    [TestCase("/\\evil.example.test")]
    [TestCase("/login\\test")]
    [TestCase("/login\r\n")]
    public void Validate_UnsafeFailureRedirect_RejectsConfiguration(
        string redirect)
    {
        // Arrange
        var options = ValidOptions();

        options.FailureRedirect = redirect;

        // Act & Assert
        Assert.Throws<InvalidOperationException>(
            () => options.Validate(isDevelopment: false));
    }

    [TestCase("")]
    [TestCase("login")]
    [TestCase("//evil.example.test")]
    [TestCase("https://evil.example.test")]
    [TestCase("/\\evil.example.test")]
    [TestCase("/login\\test")]
    [TestCase("/login\r\n")]
    public void Validate_UnsafeMfaVerifyRedirect_RejectsConfiguration(
        string redirect)
    {
        // Arrange
        var options = ValidOptions();

        options.MfaVerifyRedirect = redirect;

        // Act & Assert
        Assert.Throws<InvalidOperationException>(
            () => options.Validate(isDevelopment: false));
    }

    [TestCase("")]
    [TestCase("login")]
    [TestCase("//evil.example.test")]
    [TestCase("https://evil.example.test")]
    [TestCase("/\\evil.example.test")]
    [TestCase("/login\\test")]
    [TestCase("/login\r\n")]
    public void Validate_UnsafeMfaEnrollRedirect_RejectsConfiguration(
        string redirect)
    {
        // Arrange
        var options = ValidOptions();

        options.MfaEnrollRedirect = redirect;

        // Act & Assert
        Assert.Throws<InvalidOperationException>(
            () => options.Validate(isDevelopment: false));
    }

    [Test]
    public void MfaRedirects_Defaults_MatchTheLoginPageContract()
    {
        // Arrange
        var options = new OidcFederationOptions();

        // Act & Assert
        // The login page (useOidcMfaRedirect) accepts exactly these values.
        Assert.Multiple(() =>
        {
            Assert.That(options.MfaVerifyRedirect, Is.EqualTo("/login?mfa=verify"));
            Assert.That(options.MfaEnrollRedirect, Is.EqualTo("/login?mfa=enroll"));
        });
    }

    [TestCase("/")]
    [TestCase("/login")]
    [TestCase("/login?oidc=failed")]
    [TestCase("/login?mfa=verify")]
    [TestCase("/dashboard")]
    public void Validate_ValidLocalRedirect_AcceptsConfiguration(
        string redirect)
    {
        // Arrange
        var options = ValidOptions();

        options.SuccessRedirect = redirect;
        options.FailureRedirect = redirect;
        options.MfaVerifyRedirect = redirect;
        options.MfaEnrollRedirect = redirect;

        // Act & Assert
        Assert.DoesNotThrow(
            () => options.Validate(isDevelopment: false));
    }

    // ---------- URL construction ----------

    [Test]
    public void Url_ValidOriginAndPath_ReturnsAbsoluteUrl()
    {
        // Arrange
        var options = ValidOptions();

        options.PublicOrigin = "https://lab.example.test/";

        // Act
        var result = options.Url("/api/auth/oidc/callback");

        // Assert
        Assert.That(
            result,
            Is.EqualTo(
                "https://lab.example.test/api/auth/oidc/callback"));
    }

    // ---------- Helpers ----------

    private static OidcFederationOptions ValidOptions() =>
        new()
        {
            Enabled = true,
            Authority =
                "https://idp.example.test/realms/security-lab",
            ClientId = "security-lab",
            RequireHttpsMetadata = true,
            PublicOrigin = "https://lab.example.test",
            SuccessRedirect = "/",
            FailureRedirect = "/login?oidc=failed"
        };
}