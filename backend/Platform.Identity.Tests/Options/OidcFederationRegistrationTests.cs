using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Moq;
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
        var configuration = CreateConfiguration();
        var hostEnvironment = CreateEnvironment(environment);
        var services = CreateServices(configuration, hostEnvironment);

        // Act
        var enabled = services.AddOidcFederation(
            configuration,
            hostEnvironment);

        using var provider =
            services.BuildServiceProvider();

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
                services.Any(descriptor =>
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
        var configuration = CreateConfiguration(
            requireHttps: false);
        var hostEnvironment = CreateEnvironment(Environments.Production);
        var services = CreateServices(configuration, hostEnvironment);

        // Act
        void Register() =>
            services.AddOidcFederation(
                configuration,
                hostEnvironment);

        // Assert
        Assert.Throws<InvalidOperationException>(Register);
    }

    [Test]
    public void AddOidcFederation_DisabledConfiguration_DoesNotRegisterEvents()
    {
        // Arrange
        var configuration = CreateConfiguration(
            enabled: false);
        var hostEnvironment = CreateEnvironment(Environments.Production);
        var services = CreateServices(configuration, hostEnvironment);

        // Act
        var enabled = services.AddOidcFederation(
            configuration,
            hostEnvironment);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(enabled, Is.False);

            Assert.That(
                services.Any(descriptor =>
                    descriptor.ServiceType ==
                        typeof(OidcLoginEvents)),
                Is.False);
        });
    }

    /// <summary>
    /// The services the OIDC handler needs when its options are read: logging (Data Protection),
    /// IConfiguration (the authentication configuration provider) and the host environment.
    /// No web host is built.
    /// </summary>
    private static ServiceCollection CreateServices(
        IConfiguration configuration,
        IHostEnvironment hostEnvironment)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(configuration);
        services.AddSingleton(hostEnvironment);
        return services;
    }

    private static IHostEnvironment CreateEnvironment(string environmentName)
    {
        var environment = new Mock<IHostEnvironment>();
        environment
            .Setup(host => host.EnvironmentName)
            .Returns(environmentName);
        return environment.Object;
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