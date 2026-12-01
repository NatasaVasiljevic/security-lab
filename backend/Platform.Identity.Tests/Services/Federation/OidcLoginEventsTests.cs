using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Platform.Api.Enums.Identity;
using Platform.Api.Interfaces.Identity;
using Platform.Api.Models.Identity;
using Platform.Api.Modules.Identity.Federation;
using Platform.Audit.Contracts;
using Platform.Identity.Models.Sessions;
using Platform.Identity.Services.Audit;
using Platform.Identity.Services.Sessions;

namespace Platform.Identity.Tests.Services.Federation;

/// <summary>
/// IDN-08: the end of the OIDC callback. Every path ends in a fixed redirect with no-store, the session cookie is
/// set only for a successful login, and a database failure is never an unhandled exception.
/// </summary>
[TestFixture]
[Category("IDN-08")]
public sealed class OidcLoginEventsTests
{
    private const string Origin = "https://lab.example.org";
    private const string SuccessPath = "/";
    private const string FailurePath = "/login?oidc=failed";
    private const string Token = "opaque-session-token-value";

    private Mock<IFederatedLoginService> _login = null!;
    private Mock<ITrustedAuditWriter> _audit = null!;
    private List<AuditEventDraft> _events = null!;
    private OidcLoginEvents _handler = null!;

    [SetUp]
    public void SetUp()
    {
        _login = new Mock<IFederatedLoginService>();
        _events = [];
        _audit = new Mock<ITrustedAuditWriter>();
        _audit
            .Setup(writer => writer.WriteAsync(It.IsAny<AuditEventDraft>(), It.IsAny<AuditContext>(), It.IsAny<CancellationToken>()))
            .Callback<AuditEventDraft, AuditContext, CancellationToken>((draft, _, _) => _events.Add(draft))
            .ReturnsAsync(AuditWriteResult.Recorded(Guid.NewGuid()));

        // global:: because the test project has its own Platform.Identity.Tests.Options namespace.
        var options = global::Microsoft.Extensions.Options.Options.Create(new OidcFederationOptions
        {
            Enabled = true,
            PublicOrigin = Origin,
            SuccessRedirect = SuccessPath,
            FailureRedirect = FailurePath
        });
        var producer = new IdentityAuditProducer(
            _audit.Object, Mock.Of<ITransactionalAuditWriter>(), NullLogger<IdentityAuditProducer>.Instance);

        _handler = new OidcLoginEvents(options, _login.Object, producer, NullLogger<OidcLoginEvents>.Instance);
    }

    [Test]
    public async Task TicketReceived_SuccessfulLogin_ShouldSetSessionCookie_AndRedirectToSuccess()
    {
        // Arrange
        GivenLogin(new LoginResult(
            LoginOutcome.Success, Guid.NewGuid(), new IssuedSession(Token, Guid.NewGuid(), DateTimeOffset.UtcNow.AddHours(8))));
        var context = TicketContext(new ClaimsPrincipal(new ClaimsIdentity("oidc-test")));

        // Act
        await _handler.TicketReceived(context);

        // Assert
        var response = context.HttpContext.Response;
        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(StatusCodes.Status302Found));
            Assert.That(response.Headers.Location.ToString(), Is.EqualTo(Origin + SuccessPath));
            Assert.That(response.Headers.CacheControl.ToString(), Is.EqualTo("no-store"));
            Assert.That(response.Headers.SetCookie.ToString(), Does.Contain($"{SessionCookie.Name}={Token}"));
            Assert.That(response.Headers.SetCookie.ToString(), Does.Contain("httponly").IgnoreCase);
            Assert.That(response.Headers.Location.ToString(), Does.Not.Contain(Token));
        });
    }

    [TestCase(LoginOutcome.InvalidCredentials)]
    [TestCase(LoginOutcome.Unavailable)]
    public async Task TicketReceived_RefusedLogin_ShouldRedirectToFailure_WithoutSessionCookie(LoginOutcome outcome)
    {
        // Arrange
        GivenLogin(new LoginResult(outcome));
        var context = TicketContext(new ClaimsPrincipal(new ClaimsIdentity("oidc-test")));

        // Act
        await _handler.TicketReceived(context);

        // Assert
        AssertFailureRedirect(context.HttpContext.Response);
    }

    [Test]
    public void TicketReceived_DatabaseFailure_ShouldRedirectToFailure_WithoutThrowing()
    {
        // Arrange
        _login
            .Setup(login => login.ExecuteAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new DbUpdateException("database unavailable"));
        var context = TicketContext(new ClaimsPrincipal(new ClaimsIdentity("oidc-test")));

        // Act & Assert
        Assert.DoesNotThrowAsync(() => _handler.TicketReceived(context));
        AssertFailureRedirect(context.HttpContext.Response);
    }

    [Test]
    public async Task TicketReceived_WithoutPrincipal_ShouldAuditFailure_AndNotCallTheLoginService()
    {
        // Arrange
        var context = TicketContext(principal: null);

        // Act
        await _handler.TicketReceived(context);

        // Assert
        AssertFailureRedirect(context.HttpContext.Response);
        _login.Verify(login => login.ExecuteAsync(
            It.IsAny<ClaimsPrincipal>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never());
        AssertFailureAudit("oidc_invalid_identity");
    }

    [Test]
    public async Task AccessDenied_UserCancelledAtTheProvider_ShouldAuditFailure_AndRedirectToFailure()
    {
        // Arrange
        var http = new DefaultHttpContext();
        var context = new AccessDeniedContext(http, Scheme(), new OpenIdConnectOptions());

        // Act
        await _handler.AccessDenied(context);

        // Assert
        AssertFailureRedirect(http.Response);
        AssertFailureAudit("oidc_access_denied");
    }

    [Test]
    public async Task RemoteFailure_InvalidStateOrSignature_ShouldAuditFailure_AndRedirectToFailure()
    {
        // Arrange
        var http = new DefaultHttpContext();
        var context = new RemoteFailureContext(
            http, Scheme(), new OpenIdConnectOptions(), new AuthenticationFailureException("Correlation failed."));

        // Act
        await _handler.RemoteFailure(context);

        // Assert
        AssertFailureRedirect(http.Response);
        AssertFailureAudit("oidc_remote_failure");
    }

    [Test]
    public async Task RedirectToIdentityProvider_AnyRequest_ShouldUseTheConfiguredCallback_NotTheHostHeader()
    {
        // Arrange: a forged Host header must not change where the provider sends the code.
        var http = new DefaultHttpContext();
        http.Request.Host = new HostString("evil.example");
        var context = new RedirectContext(
            http, Scheme(), new OpenIdConnectOptions(), new AuthenticationProperties())
        {
            ProtocolMessage = new global::Microsoft.IdentityModel.Protocols.OpenIdConnect.OpenIdConnectMessage()
        };

        // Act
        await _handler.RedirectToIdentityProvider(context);

        // Assert
        Assert.That(context.ProtocolMessage.RedirectUri, Is.EqualTo(Origin + OidcFederationExtensions.CallbackPath));
    }

    // ---------- Helpers ----------

    private static AuthenticationScheme Scheme() =>
        new(OidcFederationExtensions.Scheme, null, typeof(OpenIdConnectHandler));

    private static TicketReceivedContext TicketContext(ClaimsPrincipal? principal) =>
        new(
            new DefaultHttpContext(),
            Scheme(),
            new OpenIdConnectOptions(),
            principal is null ? null! : new AuthenticationTicket(principal, OidcFederationExtensions.Scheme));

    private void GivenLogin(LoginResult result) =>
        _login
            .Setup(login => login.ExecuteAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(result);

    private static void AssertFailureRedirect(HttpResponse response)
    {
        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(StatusCodes.Status302Found));
            Assert.That(response.Headers.Location.ToString(), Is.EqualTo(Origin + FailurePath));
            Assert.That(response.Headers.CacheControl.ToString(), Is.EqualTo("no-store"));
            Assert.That(response.Headers.SetCookie.ToString(), Does.Not.Contain(SessionCookie.Name));
        });
    }

    private void AssertFailureAudit(string reasonCode)
    {
        var draft = _events.Single();
        Assert.Multiple(() =>
        {
            Assert.That(draft.EventType, Is.EqualTo(AuditEventTypes.AuthLogin));
            Assert.That(draft.Outcome, Is.EqualTo(AuditOutcome.Failure));
            Assert.That(draft.Details?["reasonCode"], Is.EqualTo(reasonCode));
        });
    }
}