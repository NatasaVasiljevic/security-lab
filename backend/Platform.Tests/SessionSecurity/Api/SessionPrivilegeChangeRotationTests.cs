using Microsoft.AspNetCore.Http;
using Microsoft.Net.Http.Headers;
using Platform.Api.Modules.SessionSecurity.Rotation;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Models.Sessions;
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
        var useCase = new RecordingRotateSessionUseCase();
        var rotation = new SessionPrivilegeChangeRotation(useCase, FixedIdentity(UserId));
        var httpContext = new DefaultHttpContext();

        var result = await rotation.RotateCurrentSessionAsync(
            httpContext, RotationTrigger.ReauthenticatedForSensitiveChange, SessionPrivilegeLevel.Elevated);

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
        var useCase = new RecordingRotateSessionUseCase();
        var rotation = new SessionPrivilegeChangeRotation(useCase, FixedIdentity(current: null));
        var httpContext = RequestWithCookie(CurrentToken);

        var result = await rotation.RotateCurrentSessionAsync(
            httpContext, RotationTrigger.ReauthenticatedForSensitiveChange, SessionPrivilegeLevel.Elevated);

        Assert.Multiple(() =>
        {
            Assert.That(result.Rotated, Is.False);
            Assert.That(result.Code, Is.EqualTo(SessionRotationCodes.InvalidRequest));
            Assert.That(useCase.Calls, Is.Empty);
        });
    }

    [Test]
    public async Task RotateCurrentSessionAsync_WhenRotationSucceeds_SetsANewCookieWithTheOriginalAbsoluteExpiry()
    {
        var fixture = new RealUseCaseFixture();
        fixture.Seed(CurrentToken, SubjectId, SessionPrivilegeLevel.Authenticated);
        var rotation = new SessionPrivilegeChangeRotation(fixture.Service, FixedIdentity(UserId));
        var httpContext = RequestWithCookie(CurrentToken);

        var result = await rotation.RotateCurrentSessionAsync(
            httpContext, RotationTrigger.ReauthenticatedForSensitiveChange, SessionPrivilegeLevel.Elevated);

        Assert.That(result.Rotated, Is.True);

        var setCookie = SetCookieHeaderValue.ParseList(httpContext.Response.Headers.SetCookie!).Single();
        Assert.Multiple(() =>
        {
            Assert.That(setCookie.Name.ToString(), Is.EqualTo(SessionCookie.Name));
            Assert.That(setCookie.Value.ToString(), Is.Not.EqualTo(CurrentToken).And.Not.Empty);
            Assert.That(setCookie.HttpOnly, Is.True);
            Assert.That(setCookie.Secure, Is.True);
            Assert.That(setCookie.SameSite, Is.EqualTo(Microsoft.Net.Http.Headers.SameSiteMode.Strict));
            Assert.That(setCookie.Expires, Is.EqualTo(AbsoluteExpiry));
        });
    }

    [Test]
    public async Task RotateCurrentSessionAsync_WhenRotationFails_DeletesTheCookie()
    {
        var fixture = new RealUseCaseFixture();
        // No session seeded: the store rejects the unknown current token.
        var rotation = new SessionPrivilegeChangeRotation(fixture.Service, FixedIdentity(UserId));
        var httpContext = RequestWithCookie(CurrentToken);

        var result = await rotation.RotateCurrentSessionAsync(
            httpContext, RotationTrigger.ReauthenticatedForSensitiveChange, SessionPrivilegeLevel.Elevated);

        Assert.That(result.Rotated, Is.False);

        var setCookie = SetCookieHeaderValue.ParseList(httpContext.Response.Headers.SetCookie!).Single();
        Assert.Multiple(() =>
        {
            Assert.That(setCookie.Name.ToString(), Is.EqualTo(SessionCookie.Name));
            Assert.That(setCookie.Value.ToString(), Is.Empty);
            Assert.That(setCookie.Expires, Is.EqualTo(DateTimeOffset.UnixEpoch));
        });
    }

    private static FixedIdentityContext FixedIdentity(Guid? current) =>
        new(current is { } userId
            ? new CallerIdentity(IsAuthenticated: true, userId, AuthLevel.Active, CurrentSessionHandle: null)
            : null);

    private static DefaultHttpContext RequestWithCookie(string token)
    {
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers.Append("Cookie", $"{SessionCookie.Name}={token}");
        return httpContext;
    }

    /// <summary>Confirms the hook never calls the use case when the request is already invalid.</summary>
    private sealed class RecordingRotateSessionUseCase : IRotateSessionUseCase
    {
        public List<RotateSessionRequest> Calls { get; } = [];

        public ValueTask<SessionRotationResult> RotateAsync(
            RotateSessionRequest? request, CancellationToken cancellationToken = default)
        {
            Calls.Add(request!);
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
