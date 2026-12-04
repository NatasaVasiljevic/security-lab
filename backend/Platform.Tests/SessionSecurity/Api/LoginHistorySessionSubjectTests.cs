using Microsoft.AspNetCore.Http;
using Platform.Access.Domain.Enums;
using Platform.Access.Middleware;
using Platform.Api.Modules.SessionSecurity.LoginHistory;
using Platform.Api.Security.IdentityAccess;
using Platform.Identity.Enums;
using Platform.Identity.Models.Sessions;
using Platform.Identity.Services.Sessions;
using Platform.Tests.SessionSecurity.TestDoubles;

// IDN-22 TIM 09
namespace Platform.Tests.SessionSecurity.Api;

// The Access subject of the login history route comes only from the server-side session, because the action is
// SessionBound. A fully signed-in session gives its user; a session that only passed the password step (MfaPending)
// gives no subject, so Access answers 401 before the controller runs. The controller checks the same thing again
// (LoginHistoryControllerTests), and the HTTP tests check both layers together.
[TestFixture]
public sealed class LoginHistorySessionSubjectTests
{
    private const string Token = "synthetic-session-token";

    private static readonly Guid UserA = Guid.Parse("a1a1a1a1-0000-0000-0000-000000000001");
    private static readonly Guid SessionHandle = Guid.Parse("c3c3c3c3-0000-0000-0000-000000000003");

    [Test]
    public async Task GetSubjectAsync_WhenSessionIsActive_ReturnsTheSessionUser()
    {
        var inner = new RecordingAccessSubjectProvider();
        var provider = new IdentitySessionSubjectProvider(inner, Sessions(AuthLevel.Active));

        var subject = await provider.GetSubjectAsync(LoginHistoryRequest());

        Assert.Multiple(() =>
        {
            Assert.That(subject?.Id, Is.EqualTo(UserA.ToString("D")));
            Assert.That(subject?.State, Is.EqualTo(AccountState.Active));
            Assert.That(inner.CallCount, Is.Zero);
        });
    }

    [Test]
    public async Task GetSubjectAsync_WhenSessionIsMfaPending_ReturnsNoSubject()
    {
        var inner = new RecordingAccessSubjectProvider();
        var provider = new IdentitySessionSubjectProvider(inner, Sessions(AuthLevel.MfaPending));

        var subject = await provider.GetSubjectAsync(LoginHistoryRequest());

        Assert.Multiple(() =>
        {
            Assert.That(subject, Is.Null);
            Assert.That(inner.CallCount, Is.Zero);
        });
    }

    private static FixedSessionManager Sessions(AuthLevel level) =>
        new(Token, new ValidateSession(SessionHandle, UserA, level));

    // A request routed to the login history endpoint, with only the session cookie set.
    private static DefaultHttpContext LoginHistoryRequest()
    {
        var context = new DefaultHttpContext();
        context.Request.Headers.Cookie = $"{SessionCookie.Name}={Token}";
        context.SetEndpoint(new Endpoint(
            _ => Task.CompletedTask,
            new EndpointMetadataCollection(new RequireAccessAttribute(LoginHistoryAccessActions.Read)),
            "login-history"));
        return context;
    }
}
