using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using NUnit.Framework;
using Platform.Access.Contracts;
using Platform.Access.Domain.Constants;
using Platform.Access.Domain.Enums;
using Platform.Api.Security.IdentityAccess;
using Platform.Api.Services.Identity;
using Platform.Audit.Application.Authorization;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Models.Sessions;
using Platform.Identity.Services.Sessions;

namespace Platform.Audit.Tests.Authorization;

/// <summary>
/// AUD-06 (S-14): <c>audit.events.read</c> takes its Access subject from the server-side session
/// (<see cref="IdentityAccessActions.SessionBound"/>). The host test keeps the real
/// <c>IAccessSubjectProvider</c> chain of Platform.Api; only the session store and the membership reader
/// are synthetic. Without the SessionBound entry a signed-in teacher gets 401 here.
/// </summary>
[TestFixture]
public sealed class CourseAuditSessionSubjectTests
{
    [Test]
    public void AuditEventsRead_IsSessionBound_ButNotAnIdentityRoute()
    {
        Assert.Multiple(() =>
        {
            Assert.That(CourseAuditReadPolicy.ActionId, Is.EqualTo(AccessActions.AuditEventsRead.Id));
            Assert.That(IdentityAccessActions.SessionBound, Does.Contain(AccessActions.AuditEventsRead.Id));
            // IdentityOwned would make SessionCheckMiddleware answer 401 session_invalid for this route;
            // the course audit API keeps the generic Access 401.
            Assert.That(IdentityAccessActions.IdentityOwned, Does.Not.Contain(AccessActions.AuditEventsRead.Id));
        });
    }

    [Test]
    public async Task ActiveSessionOfACourseTeacher_IsAllowed()
    {
        using var factory = new SessionSubjectHostFactory();

        using var response = await Get(factory, SessionSubjectTestSessions.TeacherToken);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    [Test]
    public async Task ActiveSessionWithoutMembership_IsForbidden()
    {
        using var factory = new SessionSubjectHostFactory();

        using var response = await Get(factory, SessionSubjectTestSessions.StrangerToken);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
    }

    [TestCase(null, TestName = "NoSessionCookie_IsUnauthorized")]
    [TestCase("unknown-session-token", TestName = "UnknownSession_IsUnauthorized")]
    [TestCase(SessionSubjectTestSessions.MfaPendingToken, TestName = "MfaPendingSession_IsUnauthorized")]
    public async Task WithoutAFullySignedInSession_TheCallerIsUnauthorized(string? token)
    {
        using var factory = new SessionSubjectHostFactory();

        using var response = await Get(factory, token);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    private static async Task<HttpResponseMessage> Get(SessionSubjectHostFactory factory, string? token)
    {
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        var request = new HttpRequestMessage(HttpMethod.Get, CorrelationHostFactory.ProbePath);
        if (token is not null)
            request.Headers.Add("Cookie", $"{SessionCookie.Name}={token}");
        return await client.SendAsync(request);
    }

    private sealed class SessionSubjectHostFactory : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureLogging(logging => logging.ClearProviders());
            builder.ConfigureTestServices(services =>
            {
                // IAccessSubjectProvider stays as Platform.Api registers it.
                services.RemoveAll<ISessionManager>();
                services.AddSingleton<ISessionManager, SessionSubjectTestSessions>();

                var memberships = new StubCourseAuditMemberships();
                memberships.Set(AuditAuthorizationExamples.Membership(
                    CourseRole.Teacher,
                    accountId: SessionSubjectTestSessions.TeacherId,
                    courseId: AuditTestAccess.ProbeCourseId));
                services.RemoveAll<IMembershipReader>();
                services.AddSingleton<IMembershipReader>(memberships);

                services.AddControllers().AddApplicationPart(typeof(CorrelationProbeController).Assembly);
            });
        }
    }
}

/// <summary>Synthetic sessions for the Testing host only; no real accounts or tokens.</summary>
internal sealed class SessionSubjectTestSessions : ISessionManager
{
    internal const string TeacherToken = "audit-session-subject-teacher";
    internal const string StrangerToken = "audit-session-subject-stranger";
    internal const string MfaPendingToken = "audit-session-subject-mfa-pending";

    internal static readonly Guid TeacherId = Guid.Parse("5e550000-0000-4000-8000-00000000000a");
    internal static readonly Guid StrangerId = Guid.Parse("5e550000-0000-4000-8000-00000000000b");

    public Task<ValidateSession?> ValidateAsync(string token, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(token switch
        {
            TeacherToken => Session(1, TeacherId, AuthLevel.Active),
            StrangerToken => Session(2, StrangerId, AuthLevel.Active),
            MfaPendingToken => Session(3, TeacherId, AuthLevel.MfaPending),
            _ => null
        });
    }

    private static ValidateSession? Session(int handle, Guid userId, AuthLevel level) =>
        new(Guid.Parse($"5e550000-0000-4000-8000-00000000010{handle}"), userId, level);

    public Task<int> RevokeAllForUser(Guid userId, string reason, CancellationToken ct = default) =>
        Task.FromResult(0);

    public Task<bool> RevokeSession(Guid ownerUserId, Guid sessionHandle, CancellationToken ct = default) =>
        Task.FromResult(false);

    public Task<IReadOnlyList<SessionInfo>> ListForUser(Guid userId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<SessionInfo>>(Array.Empty<SessionInfo>());
}
