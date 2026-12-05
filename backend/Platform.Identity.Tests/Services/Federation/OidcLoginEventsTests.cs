using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Npgsql;
using Platform.Identity.Enums.Login;
using Platform.Identity.Interfaces.Federation;
using Platform.Identity.Models.Login;
using Platform.Api.Modules.Identity.Federation;
using Platform.Audit.Contracts;
using Platform.Identity.Models.Sessions;
using Platform.Identity.Services.Audit;
using Platform.Identity.Services.Sessions;
using Platform.Identity.Persistence.Failures;

namespace Platform.Identity.Tests.Services.Federation;

/// <summary>
/// IDN-08: verifies OIDC callback handling, response ownership,
/// session cookie issuance, audit integration and controlled
/// handling of expected infrastructure failures.
/// </summary>
[TestFixture]
[Category("IDN-08")]
public sealed class OidcLoginEventsTests
{
    private const string Origin = "https://lab.example.org";
    private const string SuccessPath = "/";
    private const string FailurePath = "/login?oidc=failed";
    private const string MfaVerifyPath = "/login?mfa=verify";
    private const string MfaEnrollPath = "/login?mfa=enroll";
    private const string Token = "opaque-session-token-value";
    private const string CorrelationId = "oidc-test-correlation";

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
            .Setup(writer => writer.WriteAsync(
                It.IsAny<AuditEventDraft>(),
                It.IsAny<AuditContext>(),
                It.IsAny<CancellationToken>()))
            .Callback<AuditEventDraft, AuditContext, CancellationToken>(
                (draft, _, _) => _events.Add(draft))
            .ReturnsAsync(
                AuditWriteResult.Recorded(Guid.NewGuid()));

        // global:: avoids a conflict with
        // Platform.Identity.Tests.Options.
        var options =
            global::Microsoft.Extensions.Options.Options.Create(
                new OidcFederationOptions
                {
                    Enabled = true,
                    PublicOrigin = Origin,
                    SuccessRedirect = SuccessPath,
                    FailureRedirect = FailurePath,
                    MfaVerifyRedirect = MfaVerifyPath,
                    MfaEnrollRedirect = MfaEnrollPath
                });

        var producer = new IdentityAuditProducer(
            _audit.Object,
            Mock.Of<ITransactionalAuditWriter>(),
            NullLogger<IdentityAuditProducer>.Instance);

        _handler = new OidcLoginEvents(
            options,
            _login.Object,
            producer,
            new EfDatabaseFailureDetector(),
            NullLogger<OidcLoginEvents>.Instance);
    }

    // ---------- Successful login ----------

    [Test]
    public async Task TicketReceived_SuccessfulLogin_ShouldSetSessionCookie_AndRedirectToSuccess()
    {
        // Arrange
        GivenLogin(new LoginResult(
            LoginOutcome.Success,
            Guid.NewGuid(),
            new IssuedSession(
                Token,
                Guid.NewGuid(),
                DateTimeOffset.UtcNow.AddHours(8))));

        var context = TicketContext(AuthenticatedPrincipal());

        // Act
        await _handler.TicketReceived(context);

        // Assert
        var response = context.HttpContext.Response;

        Assert.Multiple(() =>
        {
            Assert.That(
                context.Result?.Handled,
                Is.True);

            Assert.That(
                response.StatusCode,
                Is.EqualTo(StatusCodes.Status302Found));

            Assert.That(
                response.Headers.Location.ToString(),
                Is.EqualTo(Origin + SuccessPath));

            Assert.That(
                response.Headers.CacheControl.ToString(),
                Is.EqualTo("no-store"));

            Assert.That(
                response.Headers.SetCookie.ToString(),
                Does.Contain($"{SessionCookie.Name}={Token}"));

            Assert.That(
                response.Headers.SetCookie.ToString(),
                Does.Contain("httponly").IgnoreCase);

            Assert.That(
                response.Headers.Location.ToString(),
                Does.Not.Contain(Token));

            Assert.That(_events, Is.Empty);
        });
    }

    // ---------- MFA after an OIDC login (IDN-06, US-19) ----------

    [Test]
    public async Task TicketReceived_MfaPendingWithMfaEnabled_SetsCookie_AndRedirectsToVerify()
    {
        // Arrange
        GivenLogin(SuccessfulLogin(
            mfaRequired: true,
            mfaEnrollmentRequired: false));

        var context = TicketContext(AuthenticatedPrincipal());

        // Act
        await _handler.TicketReceived(context);

        // Assert
        AssertMfaRedirect(context.HttpContext.Response, MfaVerifyPath);
    }

    [Test]
    public async Task TicketReceived_MfaPendingWithRequiredEnrollment_SetsCookie_AndRedirectsToEnroll()
    {
        // Arrange
        // The service reports both flags for a required enrollment.
        GivenLogin(SuccessfulLogin(
            mfaRequired: true,
            mfaEnrollmentRequired: true));

        var context = TicketContext(AuthenticatedPrincipal());

        // Act
        await _handler.TicketReceived(context);

        // Assert
        AssertMfaRedirect(context.HttpContext.Response, MfaEnrollPath);
    }

    [Test]
    public async Task TicketReceived_EnrollmentFlagAlone_StillRedirectsToEnroll()
    {
        // Arrange
        GivenLogin(SuccessfulLogin(
            mfaRequired: false,
            mfaEnrollmentRequired: true));

        var context = TicketContext(AuthenticatedPrincipal());

        // Act
        await _handler.TicketReceived(context);

        // Assert
        AssertMfaRedirect(context.HttpContext.Response, MfaEnrollPath);
    }

    [Test]
    public async Task TicketReceived_ValidPrincipal_ForwardsCorrelationIdAndCancellationToken()
    {
        // Arrange
        using var cancellation = new CancellationTokenSource();

        var principal = AuthenticatedPrincipal();

        var context = TicketContext(principal);

        context.HttpContext.TraceIdentifier = CorrelationId;
        context.HttpContext.RequestAborted = cancellation.Token;

        GivenLogin(new LoginResult(LoginOutcome.InvalidCredentials));

        // Act
        await _handler.TicketReceived(context);

        // Assert
        _login.Verify(login => login.ExecuteAsync(
                principal,
                CorrelationId,
                cancellation.Token),
            Times.Once());

        Assert.That(context.Result?.Handled, Is.True);

        AssertFailureRedirect(context.HttpContext.Response);
    }

    // ---------- Refused login ----------

    [TestCase(LoginOutcome.InvalidCredentials)]
    [TestCase(LoginOutcome.Unavailable)]
    public async Task TicketReceived_RefusedLogin_ShouldRedirectToFailure_WithoutSessionCookie(
        LoginOutcome outcome)
    {
        // Arrange
        GivenLogin(new LoginResult(outcome));

        var context = TicketContext(AuthenticatedPrincipal());

        // Act
        await _handler.TicketReceived(context);

        // Assert
        Assert.That(context.Result?.Handled, Is.True);

        AssertFailureRedirect(context.HttpContext.Response);

        // The login service already owns auditing of these outcomes.
        // The callback must not create a duplicate audit event.
        Assert.That(_events, Is.Empty);
    }

    [Test]
    public async Task TicketReceived_SuccessWithoutSession_ShouldRedirectToFailure_AndAudit()
    {
        // Arrange
        GivenLogin(new LoginResult(
            LoginOutcome.Success,
            Guid.NewGuid()));

        var context = TicketContext(AuthenticatedPrincipal());

        // Act
        await _handler.TicketReceived(context);

        // Assert
        Assert.That(context.Result?.Handled, Is.True);

        AssertFailureRedirect(context.HttpContext.Response);

        AssertFailureAudit("oidc_invalid_session_result");
    }

    [Test]
    public async Task TicketReceived_WithoutPrincipal_ShouldAuditFailure_AndNotCallTheLoginService()
    {
        // Arrange
        var context = TicketContext(principal: null);

        // Act
        await _handler.TicketReceived(context);

        // Assert
        Assert.That(context.Result?.Handled, Is.True);

        AssertFailureRedirect(context.HttpContext.Response);

        _login.Verify(login => login.ExecuteAsync(
                It.IsAny<ClaimsPrincipal>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()),
            Times.Never());

        AssertFailureAudit("oidc_invalid_identity");
    }

    // ---------- Database failures ----------

    [Test]
    public async Task TicketReceived_DatabaseFailure_ShouldRedirectToFailure_WithoutThrowing()
    {
        // Arrange
        GivenLoginFailure(
            new DbUpdateException("database unavailable"));

        var context = TicketContext(AuthenticatedPrincipal());

        // Act
        await _handler.TicketReceived(context);

        // Assert
        Assert.That(context.Result?.Handled, Is.True);

        AssertFailureRedirect(context.HttpContext.Response);

        AssertFailureAudit("oidc_callback_unavailable");
    }

    [Test]
    public async Task TicketReceived_DirectNpgsqlFailure_ShouldRedirectToFailure()
    {
        // Arrange
        GivenLoginFailure(
            new NpgsqlException("connection interrupted"));

        var context = TicketContext(AuthenticatedPrincipal());

        // Act
        await _handler.TicketReceived(context);

        // Assert
        Assert.That(context.Result?.Handled, Is.True);

        AssertFailureRedirect(context.HttpContext.Response);

        AssertFailureAudit("oidc_callback_unavailable");
    }

    [Test]
    public async Task TicketReceived_WrappedNpgsqlFailure_ShouldRedirectToFailure_WithoutThrowing()
    {
        // Arrange
        var exception = new InvalidOperationException(
            "database operation failed",
            new NpgsqlException("connection interrupted"));

        GivenLoginFailure(exception);

        var context = TicketContext(AuthenticatedPrincipal());

        // Act
        await _handler.TicketReceived(context);

        // Assert
        Assert.That(context.Result?.Handled, Is.True);

        AssertFailureRedirect(context.HttpContext.Response);

        AssertFailureAudit("oidc_callback_unavailable");
    }

    [Test]
    public async Task TicketReceived_WrappedDbUpdateFailure_ShouldRedirectToFailure_WithoutThrowing()
    {
        // Arrange
        var exception = new InvalidOperationException(
            "database operation failed",
            new DbUpdateException("database unavailable"));

        GivenLoginFailure(exception);

        var context = TicketContext(AuthenticatedPrincipal());

        // Act
        await _handler.TicketReceived(context);

        // Assert
        Assert.That(context.Result?.Handled, Is.True);

        AssertFailureRedirect(context.HttpContext.Response);

        AssertFailureAudit("oidc_callback_unavailable");
    }

    // ---------- Unexpected errors and cancellation ----------

    [Test]
    public void TicketReceived_UnrelatedInvalidOperationException_IsNotSuppressed()
    {
        // Arrange
        var exception = new InvalidOperationException(
            "unexpected programming error");

        GivenLoginFailure(exception);

        var context = TicketContext(AuthenticatedPrincipal());

        // Act & Assert
        Assert.That(
            async () => await _handler.TicketReceived(context),
            Throws.TypeOf<InvalidOperationException>());

        Assert.Multiple(() =>
        {
            Assert.That(context.Result?.Handled, Is.True);

            Assert.That(
                context.HttpContext.Response.Headers.SetCookie.ToString(),
                Does.Not.Contain(SessionCookie.Name));

            Assert.That(_events, Is.Empty);
        });
    }

    [Test]
    public void TicketReceived_CancelledRequest_PropagatesCancellation()
    {
        // Arrange
        using var cancellation = new CancellationTokenSource();

        cancellation.Cancel();

        GivenLoginFailure(
            new OperationCanceledException(cancellation.Token));

        var context = TicketContext(AuthenticatedPrincipal());

        context.HttpContext.RequestAborted = cancellation.Token;

        // Act & Assert
        Assert.That(
            async () => await _handler.TicketReceived(context),
            Throws.InstanceOf<OperationCanceledException>());

        Assert.Multiple(() =>
        {
            Assert.That(context.Result?.Handled, Is.True);

            Assert.That(
                context.HttpContext.Response.Headers.SetCookie.ToString(),
                Does.Not.Contain(SessionCookie.Name));

            Assert.That(_events, Is.Empty);
        });
    }

    // ---------- Access denied ----------

    [Test]
    public async Task AccessDenied_UserCancelledAtTheProvider_ShouldAuditFailure_AndRedirectToFailure()
    {
        // Arrange
        var http = NewHttpContext();

        var context = new AccessDeniedContext(
            http,
            Scheme(),
            new OpenIdConnectOptions());

        // Act
        await _handler.AccessDenied(context);

        // Assert
        Assert.That(context.Result?.Handled, Is.True);

        AssertFailureRedirect(http.Response);

        AssertFailureAudit("oidc_access_denied");

        _login.Verify(login => login.ExecuteAsync(
                It.IsAny<ClaimsPrincipal>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()),
            Times.Never());
    }

    [Test]
    public async Task AccessDenied_AuditDatabaseFailure_ShouldStillRedirectToFailure()
    {
        // Arrange
        GivenAuditFailure(
            new DbUpdateException("audit database unavailable"));

        var http = NewHttpContext();

        var context = new AccessDeniedContext(
            http,
            Scheme(),
            new OpenIdConnectOptions());

        // Act
        await _handler.AccessDenied(context);

        // Assert
        Assert.That(context.Result?.Handled, Is.True);

        AssertFailureRedirect(http.Response);

        VerifyAuditAttempted();
    }

    [Test]
    public async Task AccessDenied_WrappedAuditDatabaseFailure_ShouldStillRedirectToFailure()
    {
        // Arrange
        GivenAuditFailure(
            new InvalidOperationException(
                "audit database operation failed",
                new NpgsqlException("connection interrupted")));

        var http = NewHttpContext();

        var context = new AccessDeniedContext(
            http,
            Scheme(),
            new OpenIdConnectOptions());

        // Act
        await _handler.AccessDenied(context);

        // Assert
        Assert.That(context.Result?.Handled, Is.True);

        AssertFailureRedirect(http.Response);

        VerifyAuditAttempted();
    }

    // ---------- Remote failure ----------

    [Test]
    public async Task RemoteFailure_InvalidStateOrSignature_ShouldAuditFailure_AndRedirectToFailure()
    {
        // Arrange
        var http = NewHttpContext();

        var context = new RemoteFailureContext(
            http,
            Scheme(),
            new OpenIdConnectOptions(),
            new AuthenticationFailureException(
                "Correlation failed."));

        // Act
        await _handler.RemoteFailure(context);

        // Assert
        Assert.That(context.Result?.Handled, Is.True);

        AssertFailureRedirect(http.Response);

        AssertFailureAudit("oidc_remote_failure");

        _login.Verify(login => login.ExecuteAsync(
                It.IsAny<ClaimsPrincipal>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()),
            Times.Never());
    }

    [Test]
    public async Task RemoteFailure_AuditDatabaseFailure_ShouldStillRedirectToFailure()
    {
        // Arrange
        GivenAuditFailure(
            new NpgsqlException("audit database unavailable"));

        var http = NewHttpContext();

        var context = new RemoteFailureContext(
            http,
            Scheme(),
            new OpenIdConnectOptions(),
            new AuthenticationFailureException(
                "Invalid state."));

        // Act
        await _handler.RemoteFailure(context);

        // Assert
        Assert.That(context.Result?.Handled, Is.True);

        AssertFailureRedirect(http.Response);

        VerifyAuditAttempted();
    }

    [Test]
    public async Task RemoteFailure_TechnicalDetails_AreNotExposedInRedirect()
    {
        // Arrange
        const string sensitiveValue =
            "sensitive-provider-token-test-value";

        var http = NewHttpContext();

        var context = new RemoteFailureContext(
            http,
            Scheme(),
            new OpenIdConnectOptions(),
            new AuthenticationFailureException(sensitiveValue));

        // Act
        await _handler.RemoteFailure(context);

        // Assert
        Assert.That(context.Result?.Handled, Is.True);

        AssertFailureRedirect(http.Response);

        Assert.That(
            http.Response.Headers.Location.ToString(),
            Does.Not.Contain(sensitiveValue));

        AssertFailureAudit("oidc_remote_failure");
    }

    // ---------- Audit failures during callback ----------

    [Test]
    public async Task TicketReceived_WithoutPrincipalAndAuditUnavailable_ShouldStillRedirectToFailure()
    {
        // Arrange
        GivenAuditFailure(
            new DbUpdateException("audit database unavailable"));

        var context = TicketContext(principal: null);

        // Act
        await _handler.TicketReceived(context);

        // Assert
        Assert.That(context.Result?.Handled, Is.True);

        AssertFailureRedirect(context.HttpContext.Response);

        VerifyAuditAttempted();

        _login.Verify(login => login.ExecuteAsync(
                It.IsAny<ClaimsPrincipal>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()),
            Times.Never());
    }

    [Test]
    public async Task TicketReceived_LoginAndAuditDatabaseFailures_ShouldStillRedirectToFailure()
    {
        // Arrange
        GivenLoginFailure(
            new InvalidOperationException(
                "database operation failed",
                new NpgsqlException("connection interrupted")));

        GivenAuditFailure(
            new DbUpdateException("audit database unavailable"));

        var context = TicketContext(AuthenticatedPrincipal());

        // Act
        await _handler.TicketReceived(context);

        // Assert
        Assert.That(context.Result?.Handled, Is.True);

        AssertFailureRedirect(context.HttpContext.Response);

        VerifyAuditAttempted();
    }

    // ---------- Fixed callback URL ----------

    [Test]
    public async Task RedirectToIdentityProvider_AnyRequest_ShouldUseTheConfiguredCallback_NotTheHostHeader()
    {
        // Arrange
        var http = NewHttpContext();

        http.Request.Host = new HostString("evil.example");

        var context = new RedirectContext(
            http,
            Scheme(),
            new OpenIdConnectOptions(),
            new AuthenticationProperties())
        {
            ProtocolMessage =
                new global::Microsoft.IdentityModel.Protocols
                    .OpenIdConnect.OpenIdConnectMessage()
        };

        // Act
        await _handler.RedirectToIdentityProvider(context);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(
                context.ProtocolMessage.RedirectUri,
                Is.EqualTo(
                    Origin + OidcFederationExtensions.CallbackPath));

            Assert.That(
                context.ProtocolMessage.RedirectUri,
                Does.Not.Contain("evil.example"));
        });
    }

    // ---------- Helpers ----------

    private static ClaimsPrincipal AuthenticatedPrincipal() =>
        new(new ClaimsIdentity("oidc-test"));

    private static DefaultHttpContext NewHttpContext() =>
        new()
        {
            TraceIdentifier = CorrelationId
        };

    private static AuthenticationScheme Scheme() =>
        new(
            OidcFederationExtensions.Scheme,
            null,
            typeof(OpenIdConnectHandler));

    private static TicketReceivedContext TicketContext(
        ClaimsPrincipal? principal) =>
        new(
            NewHttpContext(),
            Scheme(),
            new OpenIdConnectOptions(),
            principal is null
                ? null!
                : new AuthenticationTicket(
                    principal,
                    OidcFederationExtensions.Scheme));

    private static LoginResult SuccessfulLogin(
        bool mfaRequired,
        bool mfaEnrollmentRequired) =>
        new(
            LoginOutcome.Success,
            Guid.NewGuid(),
            new IssuedSession(
                Token,
                Guid.NewGuid(),
                DateTimeOffset.UtcNow.AddMinutes(5)),
            mfaRequired,
            mfaEnrollmentRequired);

    private void AssertMfaRedirect(
        HttpResponse response,
        string expectedPath)
    {
        Assert.Multiple(() =>
        {
            Assert.That(
                response.StatusCode,
                Is.EqualTo(StatusCodes.Status302Found));

            Assert.That(
                response.Headers.Location.ToString(),
                Is.EqualTo(Origin + expectedPath));

            Assert.That(
                response.Headers.CacheControl.ToString(),
                Is.EqualTo("no-store"));

            // The MFA endpoints need the MfaPending session cookie.
            Assert.That(
                response.Headers.SetCookie.ToString(),
                Does.Contain($"{SessionCookie.Name}={Token}"));

            // The token never travels in the URL.
            Assert.That(
                response.Headers.Location.ToString(),
                Does.Not.Contain(Token));

            Assert.That(_events, Is.Empty);
        });
    }

    private void GivenLogin(LoginResult result) =>
        _login
            .Setup(login => login.ExecuteAsync(
                It.IsAny<ClaimsPrincipal>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(result);

    private void GivenLoginFailure(Exception exception) =>
        _login
            .Setup(login => login.ExecuteAsync(
                It.IsAny<ClaimsPrincipal>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(exception);

    private void GivenAuditFailure(Exception exception) =>
        _audit
            .Setup(writer => writer.WriteAsync(
                It.IsAny<AuditEventDraft>(),
                It.IsAny<AuditContext>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(exception);

    private void VerifyAuditAttempted()
    {
        _audit.Verify(writer => writer.WriteAsync(
                It.IsAny<AuditEventDraft>(),
                It.IsAny<AuditContext>(),
                It.IsAny<CancellationToken>()),
            Times.AtLeastOnce());
    }

    private static void AssertFailureRedirect(
        HttpResponse response)
    {
        Assert.Multiple(() =>
        {
            Assert.That(
                response.StatusCode,
                Is.EqualTo(StatusCodes.Status302Found));

            Assert.That(
                response.Headers.Location.ToString(),
                Is.EqualTo(Origin + FailurePath));

            Assert.That(
                response.Headers.CacheControl.ToString(),
                Is.EqualTo("no-store"));

            Assert.That(
                response.Headers.SetCookie.ToString(),
                Does.Not.Contain(SessionCookie.Name));

            Assert.That(
                response.Headers.Location.ToString(),
                Does.Not.Contain(Token));
        });
    }

    private void AssertFailureAudit(string reasonCode)
    {
        Assert.That(_events, Has.Count.EqualTo(1));

        var draft = _events.Single();

        Assert.Multiple(() =>
        {
            Assert.That(
                draft.EventType,
                Is.EqualTo(AuditEventTypes.AuthLogin));

            Assert.That(
                draft.Outcome,
                Is.EqualTo(AuditOutcome.Failure));

            Assert.That(
                draft.Details?["reasonCode"],
                Is.EqualTo(reasonCode));
        });
    }
}