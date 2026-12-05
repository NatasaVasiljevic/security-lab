using Microsoft.AspNetCore.Http;
using Microsoft.Net.Http.Headers;
using Platform.Api.Modules.SessionSecurity.Rotation;
using Platform.Identity.Enums;
using Platform.Identity.Models.Sessions;
using Platform.Identity.Services.Csrf;
using Platform.Identity.Services.Sessions;
using Platform.SessionSecurity.Application;
using Platform.SessionSecurity.Contracts;
using Platform.SessionSecurity.Domain;
using Platform.SessionSecurity.Infrastructure;
using Platform.Tests.SessionSecurity.TestDoubles;

// IDN-11 TIM 09
namespace Platform.Tests.SessionSecurity.Api;

[TestFixture]
public sealed class SessionPrivilegeChangeRotationTests
{
    private const string CurrentToken = "current-session-token";
    private static readonly Guid UserId = new("11111111-2222-3333-4444-555555555555");
    private static readonly string SubjectId = UserId.ToString("D");
    private static readonly DateTimeOffset Now = new(2026, 11, 10, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset AbsoluteExpiry = Now.AddHours(8);
    private static readonly Guid ChainId = new("22222222-3333-4444-5555-666666666666");

    [Test]
    public async Task RotateCurrentSessionAsync_WithNoCookie_ReturnsInvalidRequestWithoutCallingTheUseCase()
    {
        // Arrange
        var useCase = new RecordingRotateSessionUseCase();
        var rotation = new SessionPrivilegeChangeRotation(useCase, FixedIdentity(UserId), new FixedAntiforgery());
        var httpContext = new DefaultHttpContext();

        // Act
        var result = await rotation.RotateCurrentSessionAsync(
            httpContext, RotationTrigger.ReauthenticatedForSensitiveChange, SessionPrivilegeLevel.Elevated);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(result.Rotated, Is.False);
            Assert.That(result.Code, Is.EqualTo(SessionRotationCodes.InvalidRequest));
            Assert.That(useCase.Calls, Is.Empty);
        });
    }

    [Test]
    public async Task RotateCurrentSessionAsync_WithNoAuthenticatedUser_ReturnsInvalidRequestWithoutCallingTheUseCase()
    {
        // Arrange
        var useCase = new RecordingRotateSessionUseCase();
        var rotation = new SessionPrivilegeChangeRotation(useCase, FixedIdentity(current: null), new FixedAntiforgery());
        var httpContext = RequestWithCookie(CurrentToken);

        // Act
        var result = await rotation.RotateCurrentSessionAsync(
            httpContext, RotationTrigger.ReauthenticatedForSensitiveChange, SessionPrivilegeLevel.Elevated);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(result.Rotated, Is.False);
            Assert.That(result.Code, Is.EqualTo(SessionRotationCodes.InvalidRequest));
            Assert.That(useCase.Calls, Is.Empty);
        });
    }

    [Test]
    public async Task RotateCurrentSessionAsync_WithAnMfaPendingSession_ReturnsInvalidRequestWithoutCallingTheUseCase()
    {
        // Arrange: the second factor is not done yet, so this session must not be elevated here (IDN-06).
        var useCase = new RecordingRotateSessionUseCase();
        var rotation = new SessionPrivilegeChangeRotation(
            useCase, FixedIdentity(UserId, AuthLevel.MfaPending), new FixedAntiforgery());
        var httpContext = RequestWithCookie(CurrentToken);

        // Act
        var result = await rotation.RotateCurrentSessionAsync(
            httpContext, RotationTrigger.ReauthenticatedForSensitiveChange, SessionPrivilegeLevel.Elevated);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(result.Rotated, Is.False);
            Assert.That(result.Code, Is.EqualTo(SessionRotationCodes.InvalidRequest));
            Assert.That(useCase.Calls, Is.Empty);
        });
    }

    [TestCase(RotationTrigger.MfaCompleted)]
    [TestCase(RotationTrigger.Login)]
    public async Task RotateCurrentSessionAsync_WithATriggerThatIsNotAPrivilegeChange_ReturnsInvalidRequestWithoutCallingTheUseCase(
        RotationTrigger trigger)
    {
        // Arrange: MFA completion and login rotate the session in their own flows, never through this hook.
        var useCase = new RecordingRotateSessionUseCase();
        var rotation = new SessionPrivilegeChangeRotation(useCase, FixedIdentity(UserId), new FixedAntiforgery());
        var httpContext = RequestWithCookie(CurrentToken);

        // Act
        var result = await rotation.RotateCurrentSessionAsync(
            httpContext, trigger, SessionPrivilegeLevel.Authenticated);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(result.Rotated, Is.False);
            Assert.That(result.Code, Is.EqualTo(SessionRotationCodes.InvalidRequest));
            Assert.That(useCase.Calls, Is.Empty);
        });
    }

    [Test]
    public async Task RotateCurrentSessionAsync_WithARoleChange_CallsTheUseCase()
    {
        // Arrange
        var useCase = new RecordingRotateSessionUseCase();
        var rotation = new SessionPrivilegeChangeRotation(useCase, FixedIdentity(UserId), new FixedAntiforgery());
        var httpContext = RequestWithCookie(CurrentToken);

        // Act
        await rotation.RotateCurrentSessionAsync(httpContext, RotationTrigger.RoleChanged, SessionPrivilegeLevel.Authenticated);

        // Assert
        Assert.That(useCase.Calls.Single()?.Trigger, Is.EqualTo(RotationTrigger.RoleChanged));
    }

    [Test]
    public async Task RotateCurrentSessionAsync_WithACookie_SendsTheSubjectOfTheIdentityContext()
    {
        // Arrange
        var useCase = new RecordingRotateSessionUseCase();
        var rotation = new SessionPrivilegeChangeRotation(useCase, FixedIdentity(UserId), new FixedAntiforgery());
        var httpContext = RequestWithCookie(CurrentToken);

        // Act
        await rotation.RotateCurrentSessionAsync(
            httpContext, RotationTrigger.ReauthenticatedForSensitiveChange, SessionPrivilegeLevel.Elevated);

        // Assert
        var request = useCase.Calls.Single();
        Assert.Multiple(() =>
        {
            Assert.That(request?.SubjectId, Is.EqualTo(SubjectId));
            Assert.That(request?.CurrentToken, Is.EqualTo(CurrentToken));
        });
    }

    [Test]
    public async Task RotateCurrentSessionAsync_WhenRotationSucceeds_SetsANewCookieWithTheOriginalAbsoluteExpiry()
    {
        // Arrange
        var fixture = new RealUseCaseFixture();
        fixture.Seed(CurrentToken, SubjectId, SessionPrivilegeLevel.Authenticated);
        var rotation = new SessionPrivilegeChangeRotation(fixture.Service, FixedIdentity(UserId), new FixedAntiforgery());
        var httpContext = RequestWithCookie(CurrentToken);

        // Act
        var result = await rotation.RotateCurrentSessionAsync(
            httpContext, RotationTrigger.ReauthenticatedForSensitiveChange, SessionPrivilegeLevel.Elevated);

        // Assert
        var setCookie = ResponseCookie(httpContext, SessionCookie.Name);
        Assert.Multiple(() =>
        {
            Assert.That(result.Rotated, Is.True);
            Assert.That(setCookie.Value.ToString(), Is.Not.EqualTo(CurrentToken).And.Not.Empty);
            Assert.That(setCookie.HttpOnly, Is.True);
            Assert.That(setCookie.Secure, Is.True);
            Assert.That(setCookie.SameSite, Is.EqualTo(Microsoft.Net.Http.Headers.SameSiteMode.Strict));
            Assert.That(setCookie.Expires, Is.EqualTo(AbsoluteExpiry));
        });
    }

    [Test]
    public async Task RotateCurrentSessionAsync_WhenRotationSucceeds_IssuesACsrfTokenForTheNewSession()
    {
        // Arrange
        var fixture = new RealUseCaseFixture();
        fixture.Seed(CurrentToken, SubjectId, SessionPrivilegeLevel.Authenticated);
        var antiforgery = new FixedAntiforgery();
        var rotation = new SessionPrivilegeChangeRotation(fixture.Service, FixedIdentity(UserId), antiforgery);
        var httpContext = RequestWithCookie(CurrentToken);

        // Act
        await rotation.RotateCurrentSessionAsync(
            httpContext, RotationTrigger.ReauthenticatedForSensitiveChange, SessionPrivilegeLevel.Elevated);

        // Assert
        var newToken = ResponseCookie(httpContext, SessionCookie.Name).Value.ToString();
        Assert.Multiple(() =>
        {
            Assert.That(antiforgery.IssuedCount, Is.EqualTo(1));
            Assert.That(httpContext.Items[CsrfSessionBinding.SessionOverrideKey], Is.EqualTo(newToken));
            Assert.That(ResponseCookie(httpContext, CsrfToken.ReadableCookieName).Value.ToString(),
                Is.EqualTo(FixedAntiforgery.RequestToken));
        });
    }

    [Test]
    public async Task RotateCurrentSessionAsync_WhenRotationFails_DeletesTheSessionAndCsrfCookies()
    {
        // Arrange: no session seeded, so the store rejects the unknown current token.
        var fixture = new RealUseCaseFixture();
        var antiforgery = new FixedAntiforgery();
        var rotation = new SessionPrivilegeChangeRotation(fixture.Service, FixedIdentity(UserId), antiforgery);
        var httpContext = RequestWithCookie(CurrentToken);

        // Act
        var result = await rotation.RotateCurrentSessionAsync(
            httpContext, RotationTrigger.ReauthenticatedForSensitiveChange, SessionPrivilegeLevel.Elevated);

        // Assert
        var sessionCookie = ResponseCookie(httpContext, SessionCookie.Name);
        Assert.Multiple(() =>
        {
            Assert.That(result.Rotated, Is.False);
            Assert.That(sessionCookie.Value.ToString(), Is.Empty);
            Assert.That(sessionCookie.Expires, Is.EqualTo(DateTimeOffset.UnixEpoch));
            Assert.That(ResponseCookie(httpContext, CsrfToken.ReadableCookieName).Value.ToString(), Is.Empty);
            Assert.That(antiforgery.IssuedCount, Is.Zero);
        });
    }

    private static FixedIdentityContext FixedIdentity(Guid? current, AuthLevel level = AuthLevel.Active) =>
        new(current is { } userId
            ? new CallerIdentity(IsAuthenticated: level == AuthLevel.Active, userId, level, CurrentSessionHandle: null)
            : null);

    private static DefaultHttpContext RequestWithCookie(string token)
    {
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers.Append("Cookie", $"{SessionCookie.Name}={token}");
        return httpContext;
    }

    private static SetCookieHeaderValue ResponseCookie(HttpContext httpContext, string name) =>
        SetCookieHeaderValue.ParseList(httpContext.Response.Headers.SetCookie.OfType<string>().ToList())
            .Single(cookie => cookie.Name == name);

    /// <summary>Records the requests, so a test can check what the hook sent and that it sent nothing.</summary>
    private sealed class RecordingRotateSessionUseCase : IRotateSessionUseCase
    {
        public List<RotateSessionRequest?> Calls { get; } = [];

        public ValueTask<SessionRotationResult> RotateAsync(
            RotateSessionRequest? request, CancellationToken cancellationToken = default)
        {
            Calls.Add(request);
            return ValueTask.FromResult(SessionRotationResult.Rejected(SessionRotationCodes.InvalidRequest));
        }
    }

    private sealed class RealUseCaseFixture
    {
        public InMemorySessionRotationStore Store { get; } = new();

        public RecordingTokenGenerator Tokens { get; } = new();

        public RecordingAuditWriter Audit { get; } = new();

        public SessionRotationService Service { get; }

        public RealUseCaseFixture() =>
            Service = new SessionRotationService(Store, Tokens, Audit, new FixedTimeProvider(Now));

        public void Seed(string token, string subjectId, SessionPrivilegeLevel level) =>
            Store.Add(new RotatableSession(
                ChainId, subjectId, Tokens.ComputeHash(token), level, Now.AddMinutes(-5), AbsoluteExpiry));
    }
}
