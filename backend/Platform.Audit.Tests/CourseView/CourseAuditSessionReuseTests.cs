using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using NUnit.Framework;
using Platform.Access.Contracts;
using Platform.Access.Domain.Constants;
using Platform.Access.Domain.Enums;
using Platform.Api.Modules.Audit;
using Platform.Api.Security.IdentityAccess;
using Platform.Audit.Application;
using Platform.Audit.Contracts;
using Platform.Audit.Infrastructure.Persistence;
using Platform.Audit.Tests.Authorization;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Models.Sessions;
using Platform.Identity.Services.Sessions;
using static Platform.Audit.Tests.Authorization.AuditAuthorizationExamples;

namespace Platform.Audit.Tests.CourseView;

/// <summary>
/// AUD-06 (S-14) with the real session subject (IdentitySessionSubjectProvider, #433): the Access
/// middleware, the SEC-04 limit and S-15 all identify the caller from the one session the middleware
/// validated (<see cref="IdentityAccessActions.HandlerReadsSession"/>, review of #441). Only the session
/// store, memberships, page reader and writer are synthetic.
/// </summary>
[TestFixture]
public sealed class CourseAuditSessionReuseTests
{
    [Test]
    public void AuditEventsRead_SharesTheValidatedSession_WithItsHandler()
    {
        Assert.Multiple(() =>
        {
            Assert.That(IdentityAccessActions.HandlerReadsSession, Does.Contain(AccessActions.AuditEventsRead.Id));
            Assert.That(IdentityAccessActions.SessionBound, Is.SupersetOf(IdentityAccessActions.HandlerReadsSession));
        });
    }

    [Test]
    public async Task OneRequest_ValidatesTheSessionOnce_AndTheViewIsRecordedForThatAccount()
    {
        var sessions = new CountingSessions();
        var writer = new ValidatingTrustedAuditWriter();
        using var factory = new Host(sessions, writer, permits: null);

        using var response = await Send(factory, CountingSessions.TeacherToken);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(sessions.Validations, Is.EqualTo(1), "Access, SEC-04 and S-15 reuse the validated session.");
            Assert.That(writer.Written.Single(entry => entry.Draft.EventType == AuditEventTypes.AuditEventsViewed)
                .Context.Actor, Is.EqualTo(AuditActor.ForUser(TeacherId)));
        });
    }

    [Test]
    public async Task TheLimit_FollowsTheSessionAccount()
    {
        using var factory = new Host(new CountingSessions(), new ValidatingTrustedAuditWriter(), permits: 1);

        using var first = await Send(factory, CountingSessions.TeacherToken);
        using var second = await Send(factory, CountingSessions.TeacherToken);
        using var anonymous = await Send(factory, token: null);

        Assert.Multiple(() =>
        {
            Assert.That(first.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(second.StatusCode, Is.EqualTo(HttpStatusCode.TooManyRequests));
            Assert.That(anonymous.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized), "No account, no limit: 401 first.");
        });
    }

    private static async Task<HttpResponseMessage> Send(Host factory, string? token)
    {
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        var request = new HttpRequestMessage(HttpMethod.Get, CourseAuditEventsEndpoint.For(CourseK));
        if (token is not null)
            request.Headers.Add("Cookie", $"{SessionCookie.Name}={token}");
        return await client.SendAsync(request);
    }

    private sealed class Host(CountingSessions sessions, ValidatingTrustedAuditWriter writer, int? permits)
        : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureLogging(logging => logging.ClearProviders());
            builder.ConfigureTestServices(services =>
            {
                // IAccessSubjectProvider stays as Platform.Api registers it (session subject).
                services.RemoveAll<DbContextOptions<AuditDbContext>>();
                services.AddDbContext<AuditDbContext>(options =>
                    options.UseNpgsql(CourseAuditRouteHostFactory.UnreachableDatabase));
                services.RemoveAll<ISessionManager>();
                services.AddSingleton<ISessionManager>(sessions);

                var memberships = new StubCourseAuditMemberships();
                memberships.Set(AuditAuthorizationExamples.Membership(CourseRole.Teacher));
                services.RemoveAll<IMembershipReader>();
                services.AddSingleton<IMembershipReader>(memberships);

                services.RemoveAll<ICourseAuditEventReader>();
                services.AddSingleton<ICourseAuditEventReader>(new ScriptedCourseAuditEventReader());
                services.RemoveAll<ITrustedAuditWriter>();
                services.AddSingleton<ITrustedAuditWriter>(writer);

                if (permits is { } limit)
                {
                    services.Configure<Platform.Audit.Application.CourseView.CourseAuditRateLimitOptions>(options =>
                    {
                        options.PermitLimit = limit;
                        options.WindowSeconds = Platform.Audit.Application.CourseView.CourseAuditRateLimitOptions.MaxWindowSeconds;
                    });
                }
            });
        }
    }

    /// <summary>Synthetic session store for the Testing host only; counts every validation.</summary>
    private sealed class CountingSessions : ISessionManager
    {
        internal const string TeacherToken = "audit-session-reuse-teacher";
        private int validations;
        public int Validations => Volatile.Read(ref validations);

        public Task<ValidateSession?> ValidateAsync(string token, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            Interlocked.Increment(ref validations);
            return Task.FromResult(token == TeacherToken
                ? new ValidateSession(Guid.Parse("5e550000-0000-4000-8000-000000000201"), TeacherId, AuthLevel.Active)
                : null);
        }

        public Task<ValidateSession?> PeekAsync(string token, CancellationToken ct = default) => ValidateAsync(token, ct);

        public Task<int> RevokeAllForUser(Guid userId, string reason, CancellationToken ct = default) => Task.FromResult(0);

        public Task<bool> RevokeSession(Guid ownerUserId, Guid sessionHandle, CancellationToken ct = default) =>
            Task.FromResult(false);

        public Task<IReadOnlyList<SessionInfo>> ListForUser(Guid userId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SessionInfo>>(Array.Empty<SessionInfo>());
    }
}
