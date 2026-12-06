// ASN-04 + ASN-07, Team 16 (done in place of Team 15's members 1 and 4 with their consent)
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Platform.Api.Modules.Assignments.Commands;
using Platform.AssignmentOverview.Infrastructure;
using Platform.Assignments.Contracts;
using Platform.Audit.Contracts;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Accounts;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Models.Accounts;
using Platform.Identity.Models.Sessions;
using Platform.Identity.Services.Sessions;

namespace Platform.Tests.Assignments;

// POST /api/assignments/{id}/attempts through the real Development composition: the controller, the ASN-07
// prerequisite check (GuardedStartAttemptService), the enrollment authorization, StartAttemptService and the
// in-memory attempt store. Replaced are only the session, the account status, CSRF and the central audit store.
// Data is the Development data of the "Moji zadaci" page (student 2222).
[TestFixture]
public sealed class AssignmentStartPrerequisiteHttpTests
{
    private const string StudentId = DevelopmentAssignmentData.StudentId;
    private const string OutsiderId = "33333333-3333-3333-3333-333333333333";
    private const string CsrfValue = "test-csrf-token";

    private HostFactory _factory = null!;
    private HttpClient _client = null!;
    private DevelopmentAttemptStore _attempts = null!;

    [OneTimeSetUp]
    public void SetUp()
    {
        _factory = new HostFactory();
        _client = _factory.CreateClient();
        _attempts = _factory.Services.GetRequiredService<DevelopmentAttemptStore>();
    }

    [OneTimeTearDown]
    public void TearDown()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    [SetUp]
    public void ClearAudit() => _factory.Central.Clear();

    // ASN-07 acceptance: the prerequisite is checked on the server, not only in the interface.
    [Test]
    public async Task LockedAssignment_Returns409PrerequisiteNotMet_AndCreatesNoAttempt()
    {
        var locked = DevelopmentLockData.LockedAssignmentId;

        var response = await _client.SendAsync(Start(StudentId, locked, Guid.NewGuid()));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        Assert.That(response.Headers.CacheControl?.NoStore, Is.True);
        Assert.That(_attempts.CountFor(locked, StudentId), Is.EqualTo(0));
    }

    // The body names no prerequisite: the student sees them only in the ASN-02 list (no leak of hidden rules).
    [Test]
    public async Task LockedAssignment_BodyHasOnlyTheCode()
    {
        var response = await _client.SendAsync(Start(StudentId, DevelopmentLockData.LockedAssignmentId, Guid.NewGuid()));
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

        Assert.That(body.EnumerateObject().Select(p => p.Name), Is.EqualTo(new[] { "code" }));
        Assert.That(body.GetProperty("code").GetString(), Is.EqualTo("prerequisite_not_met"));
    }

    [Test]
    public async Task LockedAssignment_IsAuditedAsDenied()
    {
        await _client.SendAsync(Start(StudentId, DevelopmentLockData.LockedAssignmentId, Guid.NewGuid()));

        var draft = _factory.Central.Drafts.Single();
        Assert.That(draft.EventType, Is.EqualTo(AuditEventTypes.AccessDenied));
        Assert.That(draft.Outcome, Is.EqualTo(AuditOutcome.Denied));
        Assert.That(draft.Details!["policyId"], Is.EqualTo("asn04.prerequisite_not_met"));
    }

    // Same idempotency key twice (double click): one attempt, the same ID, one slot used.
    [Test]
    public async Task UnlockedAssignment_Returns201_AndSameKeyReturnsSameAttempt()
    {
        var unlocked = DevelopmentLockData.UnlockedAssignmentId;
        var key = Guid.NewGuid();

        var first = await _client.SendAsync(Start(StudentId, unlocked, key));
        var second = await _client.SendAsync(Start(StudentId, unlocked, key));

        Assert.That(first.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        Assert.That(second.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        Assert.That(await AttemptIdAsync(second), Is.EqualTo(await AttemptIdAsync(first)));
        Assert.That(_attempts.CountFor(unlocked, StudentId), Is.EqualTo(1));
    }

    // ASN-04 acceptance: above MaxAttempts (2 for rev-xss-1) the start is refused and nothing is created.
    [Test]
    public async Task AboveMaxAttempts_Returns409AttemptLimit_AndCreatesNothing()
    {
        var assignment = DevelopmentAssignmentData.SecurityAssignmentId;

        var first = await _client.SendAsync(Start(StudentId, assignment, Guid.NewGuid()));
        var second = await _client.SendAsync(Start(StudentId, assignment, Guid.NewGuid()));
        var third = await _client.SendAsync(Start(StudentId, assignment, Guid.NewGuid()));

        Assert.That(first.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        Assert.That(second.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        Assert.That(third.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        Assert.That(await third.Content.ReadAsStringAsync(), Does.Contain("attempt_limit_reached"));
        Assert.That(_attempts.CountFor(assignment, StudentId), Is.EqualTo(2));
    }

    // A course the student is not enrolled in and an unknown ID give the same 403 (SEC-01, no existence leak).
    [Test]
    public async Task ForeignCourseAndUnknownAssignment_GetSame403()
    {
        var foreign = DevelopmentAssignmentData.OtherCourseAssignmentId;

        var forbidden = await _client.SendAsync(Start(StudentId, foreign, Guid.NewGuid()));
        var missing = await _client.SendAsync(Start(StudentId, Guid.NewGuid(), Guid.NewGuid()));

        Assert.That(forbidden.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(missing.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(await forbidden.Content.ReadAsStringAsync(), Is.EqualTo(await missing.Content.ReadAsStringAsync()));
        Assert.That(_attempts.CountFor(foreign, StudentId), Is.EqualTo(0));
    }

    // Authorization runs before the prerequisite check: a non-student never learns that an assignment is locked.
    [Test]
    public async Task NotEnrolled_LockedAssignment_Gets403_NotPrerequisiteNotMet()
    {
        var locked = DevelopmentLockData.LockedAssignmentId;

        var response = await _client.SendAsync(Start(OutsiderId, locked, Guid.NewGuid()));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(await response.Content.ReadAsStringAsync(), Does.Not.Contain("prerequisite"));
        Assert.That(_attempts.CountFor(locked, OutsiderId), Is.EqualTo(0));
    }

    [Test]
    public async Task WithoutSession_Returns401_AndCreatesNothing()
    {
        var unlocked = DevelopmentLockData.UnlockedAssignmentId;
        var before = _attempts.CountFor(unlocked, StudentId);

        var response = await _client.SendAsync(Start(null, unlocked, Guid.NewGuid()));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(_attempts.CountFor(unlocked, StudentId), Is.EqualTo(before));
    }

    private static HttpRequestMessage Start(string? user, Guid assignment, Guid key)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/assignments/{assignment:D}/attempts");
        if (user is not null)
        {
            request.Headers.Add("Cookie", $"{SessionCookie.Name}={user}");
        }

        request.Headers.Add("X-CSRF-TOKEN", CsrfValue);
        request.Headers.Add("Idempotency-Key", key.ToString("D"));
        return request;
    }

    private static async Task<Guid> AttemptIdAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("attemptId").GetGuid();

    private sealed class HostFactory : WebApplicationFactory<Program>
    {
        private static readonly HashSet<string> KnownUsers = [StudentId, OutsiderId];

        public AssignmentCommandsHttpTests.RecordingAuditWriter Central { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.ConfigureLogging(logging => logging.ClearProviders());
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<ISessionManager>();
                services.AddSingleton<ISessionManager, TestSessionManager>();

                services.RemoveAll<IAccountStatusReader>();
                services.AddSingleton<IAccountStatusReader, TestAccounts>();

                services.RemoveAll<IAntiforgery>();
                services.AddSingleton<IAntiforgery, HeaderAntiforgery>();

                services.RemoveAll<IAuditWriter>();
                services.AddSingleton<IAuditWriter>(Central);

                // Development data has a fixed deadline; the clock is fixed so the test does not expire.
                services.RemoveAll<TimeProvider>();
                services.AddSingleton<TimeProvider>(new FixedClock(new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero)));
            });
        }

        private sealed class TestSessionManager : ISessionManager
        {
            public Task<ValidateSession?> ValidateAsync(string token, CancellationToken ct = default) =>
                Task.FromResult(KnownUsers.Contains(token)
                    ? new ValidateSession(Guid.NewGuid(), Guid.Parse(token), AuthLevel.Active)
                    : null);

            public Task<int> RevokeAllForUser(Guid userId, string reason, CancellationToken ct = default) =>
                throw new NotSupportedException();

            public Task<bool> RevokeSession(Guid ownerUserId, Guid sessionHandle, CancellationToken ct = default) =>
                throw new NotSupportedException();

            public Task<IReadOnlyList<SessionInfo>> ListForUser(Guid userId, CancellationToken ct = default) =>
                throw new NotSupportedException();
        }

        private sealed class TestAccounts : IAccountStatusReader
        {
            public Task<AccountSnapshot?> FindAsync(Guid accountId, CancellationToken cancellationToken = default) =>
                Task.FromResult<AccountSnapshot?>(KnownUsers.Contains(accountId.ToString("D"))
                    ? new AccountSnapshot(accountId, AccountStatus.Active)
                    : null);
        }

        private sealed class FixedClock(DateTimeOffset now) : TimeProvider
        {
            public override DateTimeOffset GetUtcNow() => now;
        }
    }

    private sealed class HeaderAntiforgery : IAntiforgery
    {
        public AntiforgeryTokenSet GetAndStoreTokens(HttpContext httpContext) => GetTokens(httpContext);

        public AntiforgeryTokenSet GetTokens(HttpContext httpContext) =>
            new(CsrfValue, "cookie-token", "RequestVerificationToken", "X-CSRF-TOKEN");

        public Task<bool> IsRequestValidAsync(HttpContext httpContext) =>
            Task.FromResult(httpContext.Request.Headers["X-CSRF-TOKEN"] == CsrfValue);

        public void SetCookieTokenAndHeader(HttpContext httpContext)
        {
        }

        public Task ValidateRequestAsync(HttpContext httpContext) =>
            httpContext.Request.Headers["X-CSRF-TOKEN"] == CsrfValue
                ? Task.CompletedTask
                : throw new AntiforgeryValidationException("CSRF token missing.");
    }
}
