using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Platform.Api.Controllers.Identity;
using Platform.Api.Modules.Identity.Federation;

namespace Platform.Identity.Tests.Services.Federation;

/// <summary>IDN-08: GET /api/auth/oidc/start. Disabled OIDC is invisible; enabled OIDC challenges with a fixed target.</summary>
[TestFixture]
[Category("IDN-08")]
public sealed class OidcControllerTests
{
    [Test]
    public void Start_OidcDisabled_ShouldReturn404()
    {
        // Arrange
        var controller = Controller(new OidcFederationOptions { Enabled = false });

        // Act
        var result = controller.Start();

        // Assert
        Assert.That(result, Is.InstanceOf<NotFoundResult>());
    }

    [Test]
    public void Start_OidcEnabled_ShouldChallengeTheOidcScheme_WithTheConfiguredRedirect_AndNoStore()
    {
        // Arrange
        var options = new OidcFederationOptions { Enabled = true, SuccessRedirect = "/" };
        var controller = Controller(options);

        // Act
        var result = controller.Start();

        // Assert
        var challenge = result as ChallengeResult;
        Assert.That(challenge, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(challenge!.AuthenticationSchemes, Is.EqualTo(new[] { OidcFederationExtensions.Scheme }));
            // The target after login comes from configuration, never from the request (no open redirect).
            Assert.That(challenge.Properties?.RedirectUri, Is.EqualTo(options.SuccessRedirect));
            Assert.That(controller.Response.Headers.CacheControl.ToString(), Is.EqualTo("no-store"));
        });
    }

    // global:: because the test project has its own Platform.Identity.Tests.Options namespace.
    private static OidcController Controller(OidcFederationOptions options) =>
        new(global::Microsoft.Extensions.Options.Options.Create(options))
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
}