using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Platform.Access.Contracts;
using Platform.Access.Domain.Constants;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Api.Modules.Access;
using Platform.Api.Modules.Access.Api;
using Platform.Api.Modules.Access.Integration;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Accounts;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Models.Sessions;
using Platform.Identity.Services.Sessions;
using IdentityAccountSnapshot = Platform.Identity.Models.Accounts.AccountSnapshot;
using AccessMembershipReader = Platform.Access.Contracts.IMembershipReader;
using AccessCourseRole = Platform.Access.Domain.Enums.CourseRole;

namespace Platform.Access.Tests.Middleware;

[TestFixture]
[NonParallelizable]
public sealed class Acc08RealAttemptHttpRouteTests
{
    private static readonly Guid AccountId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid OtherOwnerId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid CourseId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid OwnerAttemptId = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly Guid ForeignAttemptId = Guid.Parse("55555555-5555-5555-5555-555555555555");
    private static readonly Guid TeacherId = Guid.Parse("77777777-7777-7777-7777-777777777777");
    private const string SessionToken = "acc08-t10-session-token-for-isolated-http-tests";
    private const string TeacherSessionToken = "acc08-t10-teacher-session-token-for-isolated-http-tests";
    private const string PublicDenial = """{"code":"RESOURCE_UNAVAILABLE"}""";

    [Test]
    [Property("RequirementId", "ACC-08")]
    public async Task ACC08_RealAttemptAnswer_ForeignDeniedAndOwnerAllowedDespiteConflictingJson()
    {
        var provider = new AttemptProviderDouble();
        provider.Add(OwnerAttemptId, AccountId);
        provider.Add(ForeignAttemptId, OtherOwnerId);
        var audit = new RecordingAuditWriter();
        using var factory = new AttemptApiFactory(provider, audit);
        using var client = factory.CreateClient();

        using var denied = await SendAnswerAsync(client, ForeignAttemptId, AccountId);
        var deniedCorrelation = denied.Headers.GetValues("X-Correlation-ID").Single();
        var deniedAudit = audit.Writes.Single(write => write.Request.CorrelationId == deniedCorrelation);
        var deniedBody = await denied.Content.ReadAsStringAsync();
        using var missing = await SendAnswerAsync(client, Guid.NewGuid(), AccountId);
        var missingCorrelation = missing.Headers.GetValues("X-Correlation-ID").Single();
        var missingAudit = audit.Writes.Single(write => write.Request.CorrelationId == missingCorrelation);
        var missingBody = await missing.Content.ReadAsStringAsync();

        Assert.Multiple(() =>
        {
            Assert.That(denied.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(denied.Headers.CacheControl?.NoStore, Is.True);
            Assert.That(deniedBody, Is.EqualTo(PublicDenial));
            Assert.That(missing.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(missingBody, Is.EqualTo(deniedBody));
            Assert.That(deniedAudit.Request.Subject?.Id, Is.EqualTo(AccountId.ToString("D")));
            Assert.That(deniedAudit.Request.Resource?.Id, Is.EqualTo(ForeignAttemptId.ToString("D")));
            Assert.That(deniedAudit.Decision.CorrelationId, Is.EqualTo(deniedCorrelation));
            Assert.That(deniedAudit.Decision.Outcome, Is.EqualTo(AccessOutcome.Deny));
            Assert.That(deniedAudit.Decision.DenialReason, Is.EqualTo(AccessDenialReason.PolicyDenied));
            Assert.That(missingAudit.Decision.Outcome, Is.EqualTo(AccessOutcome.Deny));
            Assert.That(missingAudit.Decision.CorrelationId, Is.EqualTo(missingCorrelation));
            Assert.That(provider.MetadataReads, Is.GreaterThan(0));
            Assert.That(provider.MetadataAttemptIds, Does.Contain(ForeignAttemptId));
            Assert.That(provider.AnswerReads, Is.Zero);
            Assert.That(provider.DraftWrites, Is.Zero);
        });

        using var allowed = await SendAnswerAsync(client, OwnerAttemptId, OtherOwnerId);
        var allowedCorrelation = allowed.Headers.GetValues("X-Correlation-ID").Single();
        var allowedAudits = audit.Writes
            .Where(write => write.Request.CorrelationId == allowedCorrelation)
            .ToArray();
        var view = await allowed.Content.ReadFromJsonAsync<AttemptView>();

        Assert.Multiple(() =>
        {
            Assert.That(allowed.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(view?.Id, Is.EqualTo(OwnerAttemptId));
            Assert.That(view?.Answer, Is.EqualTo("updated by the authenticated owner"));
            Assert.That(allowedAudits, Has.Length.EqualTo(2));
            Assert.That(allowedAudits.All(write =>
                write.Request.Subject?.Id == AccountId.ToString("D") &&
                write.Request.Resource?.Id == OwnerAttemptId.ToString("D") &&
                write.Decision.Outcome == AccessOutcome.Allow), Is.True);
            Assert.That(provider.AnswerReads, Is.Zero);
            Assert.That(provider.DraftWrites, Is.EqualTo(1));
            Assert.That(provider.LastWrite?.ActorId, Is.EqualTo(AccountId));
            Assert.That(provider.LastWrite?.Snapshot.Id, Is.EqualTo(OwnerAttemptId));
            Assert.That(provider.LastWrite?.CorrelationId, Is.EqualTo(allowedCorrelation));
        });
    }

    [TestCase(false, HttpStatusCode.OK)]
    [TestCase(true, HttpStatusCode.NotFound)]
    [Property("RequirementId", "ACC-08")]
    public async Task ACC08_RealAttemptReview_RequiresTeacherAndEnrolledStudentOwner(
        bool assistantOwnsAttempt, HttpStatusCode expectedTeacherStatus)
    {
        var provider = new AttemptProviderDouble();
        var owner = assistantOwnsAttempt ? AccountId : OtherOwnerId;
        provider.Add(ForeignAttemptId, owner, AttemptState.AwaitingManualReview);
        var audit = new RecordingAuditWriter();
        using var factory = new AttemptApiFactory(provider, audit, AccessCourseRole.Assistant);
        using var teacher = factory.CreateClient();
        using var assistant = factory.CreateClient();
        var route = $"/api/resource-attempts/{ForeignAttemptId:D}/review";
        teacher.DefaultRequestHeaders.Add("Cookie", $"{SessionCookie.Name}={TeacherSessionToken}");
        assistant.DefaultRequestHeaders.Add("Cookie", $"{SessionCookie.Name}={SessionToken}");

        using var teacherResponse = await teacher.GetAsync(route);
        Assert.That(teacherResponse.StatusCode, Is.EqualTo(expectedTeacherStatus));
        var expectedAnswerReads = expectedTeacherStatus == HttpStatusCode.OK ? 1 : 0;
        if (expectedTeacherStatus == HttpStatusCode.OK)
            Assert.That(await teacherResponse.Content.ReadFromJsonAsync<AttemptView>(),
                Is.EqualTo(new AttemptView(ForeignAttemptId, "review answer", 1)));
        else
            Assert.That(await teacherResponse.Content.ReadAsStringAsync(), Is.EqualTo(PublicDenial));
        Assert.That(provider.AnswerReads, Is.EqualTo(expectedAnswerReads));

        using var denied = await assistant.GetAsync(route);
        var correlationId = denied.Headers.GetValues("X-Correlation-ID").Single();
        var decisions = audit.Writes.Where(write => write.Request.CorrelationId == correlationId).ToArray();
        var deniedBody = await denied.Content.ReadAsStringAsync();

        Assert.Multiple(() =>
        {
            Assert.That(denied.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(deniedBody, Is.EqualTo(PublicDenial));
            Assert.That(decisions, Has.Length.EqualTo(2));
            Assert.That(decisions.All(write => write.Request.Action == AccessActions.AttemptReadCourse.Id &&
                write.Decision.Outcome == AccessOutcome.Allow), Is.True, "The ACC-04 boundary denies after central approval.");
            Assert.That(provider.AnswerReads, Is.EqualTo(expectedAnswerReads));
            Assert.That(provider.DraftWrites, Is.Zero);
        });
    }

    [Test]
    public async Task ACC08_OwnerReadLoadsOneFreshAttemptSnapshotPerDecision()
    {
        var provider = new AttemptProviderDouble();
        provider.Add(OwnerAttemptId, AccountId);
        using var factory = new AttemptApiFactory(provider, new RecordingAuditWriter());
        var access = factory.Services.GetRequiredService<IAccessDecision>();
        var request = new AccessRequest(
            new SubjectRef(AccountId.ToString("D"), AccountState.Active),
            AccessActions.AttemptRead.Id,
            new ResourceRef("attempt", OwnerAttemptId.ToString("D")),
            "snapshot-test");

        var first = await access.DecideAsync(request);
        Assert.That(first.Outcome, Is.EqualTo(AccessOutcome.Allow));
        Assert.That(provider.MetadataReads, Is.EqualTo(1));

        provider.Add(OwnerAttemptId, OtherOwnerId);
        var second = await access.DecideAsync(request);
        Assert.That(second.Outcome, Is.EqualTo(AccessOutcome.Deny));
        Assert.That(provider.MetadataReads, Is.EqualTo(2));
    }

    [Test]
    [Property("RequirementId", "ACC-08")]
    public async Task ACC08_RealAttemptAnswer_ForeignDenialPersistsWithoutSuccessOrWrite()
    {
        var configuredConnection = Environment.GetEnvironmentVariable("AUDIT_TEST_RUNTIME_CONNECTION_STRING");
        if (string.IsNullOrWhiteSpace(configuredConnection))
        {
            Assert.Ignore("Set AUDIT_TEST_RUNTIME_CONNECTION_STRING to run the persistent ACC-04 denial test.");
            return;
        }

        var connectionString = new NpgsqlConnectionStringBuilder(configuredConnection) { Pooling = false }.ConnectionString;
        var provider = new AttemptProviderDouble();
        provider.Add(ForeignAttemptId, OtherOwnerId);
        using var factory = new AttemptApiFactory(provider)
            .WithWebHostBuilder(builder => builder.UseSetting("ConnectionStrings:Audit", connectionString));
        using var client = factory.CreateClient();

        var httpTime = Stopwatch.StartNew();
        using var denied = await SendAnswerAsync(client, ForeignAttemptId, AccountId);
        httpTime.Stop();
        Assert.That(denied.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(await denied.Content.ReadAsStringAsync(), Is.EqualTo(PublicDenial));
        var correlationId = denied.Headers.GetValues("X-Correlation-ID").Single();
        Assert.That(correlationId, Is.Not.Empty);

        var verificationTime = Stopwatch.StartNew();
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            """
            SELECT event_type, outcome, correlation_id, actor_id, details::text
            FROM audit.audit_events
            WHERE correlation_id = @correlationId
            """,
            connection);
        command.Parameters.AddWithValue("correlationId", correlationId);
        await using var rows = await command.ExecuteReaderAsync();

        Assert.That(await rows.ReadAsync(), Is.True, "the denial must be persisted before the HTTP response");
        using var details = JsonDocument.Parse(rows.GetString(4));
        Assert.Multiple(() =>
        {
            Assert.That(rows.GetString(0), Is.EqualTo("access.denied"));
            Assert.That(rows.GetString(1), Is.EqualTo("Denied"));
            Assert.That(rows.GetString(2), Is.EqualTo(correlationId));
            Assert.That(rows.GetGuid(3), Is.EqualTo(AccountId));
            Assert.That(details.RootElement.GetProperty("action").GetString(), Is.EqualTo(AttemptPolicy.Update));
            Assert.That(details.RootElement.GetProperty("denialReason").GetString(), Is.EqualTo("policy_denied"));
            Assert.That(details.RootElement.GetProperty("policyId").GetString(), Is.EqualTo("acc04.runtime.draft"));
            Assert.That(details.RootElement.GetProperty("policyVersion").GetString(), Is.EqualTo("v1"));
            Assert.That(provider.MetadataAttemptIds, Does.Contain(ForeignAttemptId));
            Assert.That(provider.AnswerReads, Is.Zero);
            Assert.That(provider.DraftWrites, Is.Zero);
        });
        Assert.That(await rows.ReadAsync(), Is.False, "the request must have exactly one audit row and no success event");
        verificationTime.Stop();
        TestContext.Progress.WriteLine(
            $"Persistent ACC-04 denial measurement: metadataReads={provider.MetadataReads}, " +
            $"answerReads={provider.AnswerReads}, draftWrites={provider.DraftWrites}, auditRowsWritten=1, verificationReads=1, " +
            $"httpMs={httpTime.Elapsed.TotalMilliseconds:F3}, verificationReadMs={verificationTime.Elapsed.TotalMilliseconds:F3}.");
    }

    private static async Task<HttpResponseMessage> SendAnswerAsync(
        HttpClient client,
        Guid attemptId,
        Guid conflictingOwnerId)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Put,
            $"/api/resource-attempts/{attemptId:D}/answer")
        {
            Content = JsonContent.Create(new
            {
                answer = "updated by the authenticated owner",
                expectedVersion = 1,
                userId = OtherOwnerId,
                ownerId = conflictingOwnerId,
                courseId = OtherOwnerId,
                role = "Administrator",
                status = "Submitted"
            })
        };
        request.Headers.Add("X-Coursework-Request", "1");
        request.Headers.Add("Cookie", $"{SessionCookie.Name}={SessionToken}");
        return await client.SendAsync(request);
    }

    private sealed class AttemptApiFactory(
        AttemptProviderDouble provider,
        RecordingAuditWriter? audit = null,
        AccessCourseRole role = AccessCourseRole.Student) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.UseSetting(AttemptEndpoints.EnabledSetting, "true");
            builder.UseSetting("Access:DevelopmentSources", "false");
            builder.UseSetting("ConnectionStrings:Identity", "Host=127.0.0.1;Database=access_test;Username=test;Password=test");
            builder.UseSetting("CourseworkAttempts:ProviderBaseUrl", "https://att.example.invalid/v1/");
            builder.UseSetting("CourseworkAttempts:ProviderToken", AttemptProviderDouble.TestToken);
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IAntiforgery>();
                services.AddSingleton<IAntiforgery, TestAntiforgery>();
                services.RemoveAll<ISessionManager>();
                services.AddSingleton<ISessionManager, FixedSessionManager>();
                services.RemoveAll<IAccountStatusReader>();
                services.AddSingleton<IAccountStatusReader, FixedAccountStatusReader>();
                services.RemoveAll<AccessMembershipReader>();
                services.AddSingleton<AccessMembershipReader>(new FixedMembershipReader(role));
                if (audit is not null)
                {
                    services.RemoveAll<IAccessAuditWriter>();
                    services.AddSingleton<IAccessAuditWriter>(audit);
                }
                services.AddHttpClient<HttpAttemptStore>()
                    .ConfigurePrimaryHttpMessageHandler(() => new AttemptProviderHandler(provider));
            });
        }
    }

    private sealed class FixedSessionManager : ISessionManager
    {
        public Task<int> RevokeAllForUser(Guid userId, string reason, CancellationToken ct = default) =>
            Task.FromResult(0);

        public Task<bool> RevokeSession(Guid ownerUserId, Guid sessionHandle, CancellationToken ct = default) =>
            Task.FromResult(false);

        public Task<ValidateSession?> ValidateAsync(string token, CancellationToken ct = default) =>
            Task.FromResult<ValidateSession?>(token switch
            {
                SessionToken => new ValidateSession(Guid.Parse("66666666-6666-6666-6666-666666666666"), AccountId, AuthLevel.Active),
                TeacherSessionToken => new ValidateSession(Guid.Parse("88888888-8888-8888-8888-888888888888"), TeacherId, AuthLevel.Active),
                _ => null
            });

        public Task<IReadOnlyList<SessionInfo>> ListForUser(Guid userId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SessionInfo>>(Array.Empty<SessionInfo>());
    }

    private sealed class FixedAccountStatusReader : IAccountStatusReader
    {
        public Task<IdentityAccountSnapshot?> FindAsync(Guid accountId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IdentityAccountSnapshot?>(accountId == AccountId || accountId == TeacherId || accountId == OtherOwnerId
                ? new IdentityAccountSnapshot(accountId, AccountStatus.Active)
                : null);
    }

    private sealed class FixedMembershipReader(AccessCourseRole role) : AccessMembershipReader
    {
        public ValueTask<CourseMembership?> GetAsync(
            Guid accountId,
            Guid courseId,
            CancellationToken cancellationToken = default)
        {
            AccessCourseRole? memberRole = accountId == AccountId ? role
                : accountId == TeacherId ? AccessCourseRole.Teacher
                : accountId == OtherOwnerId ? AccessCourseRole.Student
                : null;
            if (courseId != CourseId || memberRole is null)
                return ValueTask.FromResult<CourseMembership?>(null);

            return ValueTask.FromResult<CourseMembership?>(new CourseMembership(
                accountId,
                courseId,
                memberRole.Value,
                MembershipStatus.Active,
                memberRole == AccessCourseRole.Assistant
                    ? new HashSet<string>(StringComparer.Ordinal) { AccessActions.AttemptReadCourse.Id }
                    : new HashSet<string>(StringComparer.Ordinal)));
        }
    }

    private sealed class TestAntiforgery : IAntiforgery
    {
        public AntiforgeryTokenSet GetAndStoreTokens(HttpContext httpContext) => Tokens();
        public AntiforgeryTokenSet GetTokens(HttpContext httpContext) => Tokens();
        public Task<bool> IsRequestValidAsync(HttpContext httpContext) => Task.FromResult(true);
        public Task ValidateRequestAsync(HttpContext httpContext) => Task.CompletedTask;
        public void SetCookieTokenAndHeader(HttpContext httpContext) { }

        private static AntiforgeryTokenSet Tokens() =>
            new("test-cookie", "test-request", "__RequestVerificationToken", "X-CSRF-TOKEN");
    }

    private sealed class RecordingAuditWriter : IAccessAuditWriter
    {
        public List<(AccessRequest Request, AccessDecision Decision)> Writes { get; } = [];

        public ValueTask WriteAsync(
            AccessRequest request,
            AccessDecision decision,
            CancellationToken cancellationToken = default)
        {
            Writes.Add((request, decision));
            return ValueTask.CompletedTask;
        }

        public ValueTask WriteAsync(
            AccessRequest request,
            AccessDecision decision,
            DecisionTrace trace,
            CancellationToken cancellationToken = default)
        {
            Writes.Add((request, decision));
            return ValueTask.CompletedTask;
        }
    }

    private sealed class AttemptProviderHandler(AttemptProviderDouble provider) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            provider.SendAsync(request, cancellationToken);
    }

    private sealed class AttemptProviderDouble
    {
        public const string TestToken = "fictional-test-token-for-acc08-real-route-integration";
        private readonly Dictionary<Guid, AttemptSnapshot> attempts = [];

        public int MetadataReads { get; private set; }
        public HashSet<Guid> MetadataAttemptIds { get; } = [];
        public int AnswerReads { get; private set; }
        public int DraftWrites { get; private set; }
        public AuthorizedDraftWrite? LastWrite { get; private set; }

        public void Add(Guid id, Guid ownerId, AttemptState state = AttemptState.InProgress) =>
            attempts[id] = new AttemptSnapshot(id, ownerId, CourseId, state, 1);

        public async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            if (request.Headers.Authorization?.Parameter != TestToken ||
                !request.Headers.TryGetValues(HttpAttemptStore.ContractHeader, out var contract) ||
                !contract.SequenceEqual([HttpAttemptStore.Contract], StringComparer.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.Unauthorized);
            }

            var parts = request.RequestUri!.AbsolutePath.Trim('/').Split('/');
            if (parts.Length != 4 || parts[0] != "v1" || parts[1] != "attempts" ||
                !Guid.TryParse(parts[2], out var id) || !attempts.TryGetValue(id, out var snapshot))
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            if (request.Method == HttpMethod.Get && parts[3] == "metadata")
            {
                MetadataReads++;
                MetadataAttemptIds.Add(id);
                return Success(snapshot);
            }

            if (request.Method == HttpMethod.Post && parts[3] == "authorized-read")
            {
                AnswerReads++;
                var expected = await request.Content!.ReadFromJsonAsync<AuthorizedAnswerRead>(
                    cancellationToken: cancellationToken);
                return expected?.Snapshot == snapshot
                    ? Success(new AttemptView(id, "review answer", snapshot.Version))
                    : new HttpResponseMessage(HttpStatusCode.Conflict);
            }

            if (request.Method == HttpMethod.Post && parts[3] == "authorized-draft")
            {
                LastWrite = await request.Content!.ReadFromJsonAsync<AuthorizedDraftWrite>(
                    cancellationToken: cancellationToken);
                if (LastWrite is null || LastWrite.Snapshot != snapshot ||
                    LastWrite.ActorId != snapshot.OwnerId || LastWrite.ExpectedVersion != snapshot.Version)
                {
                    return new HttpResponseMessage(HttpStatusCode.Conflict);
                }

                DraftWrites++;
                var updated = new AttemptView(id, LastWrite.Answer, snapshot.Version + 1);
                return Success(new DraftWriteReceipt(updated, Guid.NewGuid()));
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        private static HttpResponseMessage Success<T>(T value)
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(value)
            };
            response.Headers.Add(HttpAttemptStore.ContractHeader, HttpAttemptStore.Contract);
            return response;
        }
    }
}
