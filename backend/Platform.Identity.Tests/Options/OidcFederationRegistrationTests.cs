using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Platform.Api.Modules.Identity.Federation;

namespace Platform.Identity.Tests.Options;

[TestFixture]
[Category("IDN-08")]
public sealed class OidcFederationRegistrationTests
{
    [TestCase(
    "Development",
    CookieSecurePolicy.SameAsRequest)]
    [TestCase(
    "Production",
    CookieSecurePolicy.Always)]
    public void AddOidcFederation_ValidConfiguration_RegistersSecureOptions(
        string environment,
        CookieSecurePolicy expectedSecurePolicy)
    {
        // Arrange
        var builder = WebApplication.CreateBuilder(
            new WebApplicationOptions
            {
                EnvironmentName = environment
            });

        var configuration = CreateConfiguration();

        // Act
        var enabled = builder.Services.AddOidcFederation(
            configuration,
            builder.Environment);

        using var provider =
            builder.Services.BuildServiceProvider();

        var options = provider
            .GetRequiredService<
                IOptionsMonitor<OpenIdConnectOptions>>()
            .Get(OidcFederationExtensions.Scheme);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(enabled, Is.True);

            Assert.That(
                options.ResponseType,
                Is.EqualTo(OpenIdConnectResponseType.Code));

            Assert.That(
                options.ResponseMode,
                Is.EqualTo(OpenIdConnectResponseMode.Query));

            Assert.That(options.UsePkce, Is.True);
            Assert.That(options.MapInboundClaims, Is.False);
            Assert.That(options.SaveTokens, Is.False);

            Assert.That(
                options.GetClaimsFromUserInfoEndpoint,
                Is.False);

            Assert.That(
                options.RequireHttpsMetadata,
                Is.True);

            Assert.That(
                options.CallbackPath.Value,
                Is.EqualTo(
                    OidcFederationExtensions.CallbackPath));

            Assert.That(
                options.CorrelationCookie.SameSite,
                Is.EqualTo(SameSiteMode.Lax));

            Assert.That(
                options.NonceCookie.SameSite,
                Is.EqualTo(SameSiteMode.Lax));

            Assert.That(
                options.CorrelationCookie.SecurePolicy,
                Is.EqualTo(expectedSecurePolicy));

            Assert.That(
                options.NonceCookie.SecurePolicy,
                Is.EqualTo(expectedSecurePolicy));

            Assert.That(
                options.EventsType,
                Is.EqualTo(typeof(OidcLoginEvents)));

            Assert.That(
                options.SignInScheme,
                Is.EqualTo(
                    OidcFederationExtensions.ExternalCookieScheme));

            Assert.That(
                options.Scope,
                Is.EquivalentTo(
                    new[] { "openid", "email" }));

            Assert.That(
                builder.Services.Any(descriptor =>
                    descriptor.ServiceType ==
                        typeof(OidcLoginEvents) &&
                    descriptor.Lifetime ==
                        ServiceLifetime.Scoped),
                Is.True);
        });
    }

    [Test]
    public void AddOidcFederation_InsecureProductionConfiguration_RejectsSettings()
    {
        // Arrange
        var builder = WebApplication.CreateBuilder(
            new WebApplicationOptions
            {
                EnvironmentName = Environments.Production
            });

        var configuration = CreateConfiguration(
            requireHttps: false);

        // Act & Assert
        Assert.Throws<InvalidOperationException>(() =>
            builder.Services.AddOidcFederation(
                configuration,
                builder.Environment));
    }

    [Test]
    public void AddOidcFederation_DisabledConfiguration_DoesNotRegisterEvents()
    {
        // Arrange
        var builder = WebApplication.CreateBuilder();

        var configuration = CreateConfiguration(
            enabled: false);

        // Act
        var enabled = builder.Services.AddOidcFederation(
            configuration,
            builder.Environment);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(enabled, Is.False);

            Assert.That(
                builder.Services.Any(descriptor =>
                    descriptor.ServiceType ==
                        typeof(OidcLoginEvents)),
                Is.False);
        });
    }

    private static IConfiguration CreateConfiguration(
        bool enabled = true,
        bool requireHttps = true) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["Oidc:Enabled"] = enabled.ToString(),
                    ["Oidc:Authority"] =
                        "https://idp.example.test/realms/security-lab",
                    ["Oidc:ClientId"] = "security-lab",
                    ["Oidc:PublicOrigin"] =
                        "https://lab.example.test",
                    ["Oidc:RequireHttpsMetadata"] =
                        requireHttps.ToString(),
                    ["Oidc:SuccessRedirect"] = "/",
                    ["Oidc:FailureRedirect"] =
                        "/login?oidc=failed"
                })
            .Build();
}