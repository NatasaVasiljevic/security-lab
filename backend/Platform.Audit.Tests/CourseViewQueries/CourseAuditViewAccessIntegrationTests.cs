using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NUnit.Framework;
using Platform.Access.Application.Services;
using Platform.Access.Composition;
using Platform.Access.Contracts;
using Platform.Access.Domain.Constants;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Audit.Application;
using Platform.Audit.Application.Authorization;
using Platform.Audit.Application.CourseView;
using Platform.Audit.Composition;
using Platform.Audit.Contracts;
using Platform.Audit.Domain;

namespace Platform.Audit.Tests.CourseViewQueries;

// In-process integration of the real S-08 policy/Access engine, S-07 query stages and S-06
// writer. Membership freshness and storage are test doubles: these are not PostgreSQL,
// Membership EF, HTTP authentication, or full host/database integration tests.
[TestFixture]
public sealed class CourseAuditViewAccessIntegrationTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid ViewerId = Guid.Parse("15151515-1515-4515-8515-151515151501");
    private static readonly Guid OtherAccountId = Guid.Parse("15151515-1515-4515-8515-151515151502");
    private static readonly Guid FilterActorId = Guid.Parse("15151515-1515-4515-8515-151515151503");
    private static readonly Guid CourseK = Guid.Parse("15151515-1515-4515-8515-151515151511");
    private static readonly Guid CourseL = Guid.Parse("15151515-1515-4515-8515-151515151512");

    [Test]
    public async Task TeacherInKAndStudentInL_ReadsOnlyK_ThroughRealPublicAccessComposition()
    {
        using var fixture = new AccessFixture();
        fixture.State.SetMembership(CourseK, CourseRole.Teacher);
        fixture.State.SetMembership(CourseL, CourseRole.Student);
        using var scope = fixture.Provider.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<ICourseAuditViewQueryService>();

        var allowed = await service.QueryAsync(new(CourseK));
        var denied = await service.QueryAsync(new(CourseL));

        Assert.Multiple(() =>
        {
            Assert.That(fixture.Provider.GetRequiredService<IAccessDecision>(), Is.TypeOf<DefaultDenyAccessDecision>());
            Assert.That(fixture.Provider.GetRequiredService<IAccessPolicyRegistry>()
                .TryGet(AccessActions.AuditEventsRead.Id, out var policy), Is.True);
            Assert.That(policy, Is.TypeOf<CourseAuditReadPolicy>());
            Assert.That(allowed.Status, Is.EqualTo(CourseAuditViewQueryStatus.Ok));
            Assert.That(allowed.Page!.CourseId, Is.EqualTo(CourseK));
            AssertDenied(denied);
            Assert.That(fixture.State.Reads.Select(item => item.CourseId), Is.EqualTo(new[] { CourseK }));
            Assert.That(fixture.State.Events.Select(item => item.CourseId), Is.EqualTo(new Guid?[] { CourseK }));
            Assert.That(fixture.State.MembershipCalls, Is.EqualTo(new[] { (ViewerId, CourseK), (ViewerId, CourseL) }));
        });
    }

    [TestCase("audit.events.read", true)]
    [TestCase("Audit.Events.Read", false)]
    [TestCase("audit.events.*", false)]
    [TestCase("audit.events.read.extra", false)]
    [TestCase("audit.events.viewed", false)]
    public async Task Assistant_RequiresExactDelegatedAction_InTheRequestedCourse(string action, bool expectedAllow)
    {
        using var fixture = new AccessFixture();
        // Deliberately case-insensitive: S-08 must still compare the action ordinally.
        fixture.State.SetMembership(CourseK, CourseRole.Assistant, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { action });
        fixture.State.SetMembership(CourseL, CourseRole.Assistant);
        using var scope = fixture.Provider.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<ICourseAuditViewQueryService>();

        var inK = await service.QueryAsync(new(CourseK));
        var inL = await service.QueryAsync(new(CourseL));

        Assert.Multiple(() =>
        {
            Assert.That(inK.Status, Is.EqualTo(expectedAllow ? CourseAuditViewQueryStatus.Ok : CourseAuditViewQueryStatus.Forbidden));
            if (!expectedAllow)
                Assert.That(inK.Page, Is.Null);
            AssertDenied(inL);
            Assert.That(fixture.State.Reads.Count, Is.EqualTo(expectedAllow ? 1 : 0));
            Assert.That(fixture.State.Reads.All(item => item.CourseId == CourseK), Is.True);
            Assert.That(fixture.State.Events.Count, Is.EqualTo(expectedAllow ? 1 : 0));
        });
    }

    [Test]
    public async Task MembershipRevoked_AfterSuccessfulView_IsDeniedOnNextCallInSameScope()
    {
        using var fixture = new AccessFixture();
        fixture.State.SetMembership(CourseK, CourseRole.Teacher);
        using var scope = fixture.Provider.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<ICourseAuditViewQueryService>();
        var first = await service.QueryAsync(new(CourseK));

        fixture.State.Memberships[(ViewerId, CourseK)] =
            fixture.State.Memberships[(ViewerId, CourseK)] with { Status = MembershipStatus.Left };
        var next = await service.QueryAsync(new(CourseK));

        Assert.Multiple(() =>
        {
            Assert.That(first.Status, Is.EqualTo(CourseAuditViewQueryStatus.Ok));
            AssertDenied(next);
            Assert.That(fixture.State.MembershipCalls, Has.Count.EqualTo(2));
            Assert.That(fixture.State.Reads, Has.Count.EqualTo(1));
            Assert.That(fixture.State.Events, Has.Count.EqualTo(1));
        });
    }

    [Test]
    public async Task DelegationRevoked_AfterSuccessfulView_IsDeniedOnNextCallInSameScope()
    {
        using var fixture = new AccessFixture();
        fixture.State.SetMembership(CourseK, CourseRole.Assistant);
        fixture.State.Grants.Add(new(ViewerId, CourseK, AccessActions.AuditEventsRead.Id, Now.AddHours(1)));
        using var scope = fixture.Provider.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<ICourseAuditViewQueryService>();
        var first = await service.QueryAsync(new(CourseK));

        fixture.State.Grants[0] = fixture.State.Grants[0] with { Revoked = true };
        var next = await service.QueryAsync(new(CourseK));

        Assert.Multiple(() =>
        {
            Assert.That(first.Status, Is.EqualTo(CourseAuditViewQueryStatus.Ok));
            AssertDenied(next);
            Assert.That(fixture.State.MembershipCalls, Has.Count.EqualTo(2));
            Assert.That(fixture.State.Reads, Has.Count.EqualTo(1));
            Assert.That(fixture.State.Events, Has.Count.EqualTo(1));
        });
    }

    [Test]
    public async Task DelegationExpiresAtServerClockBoundary_NextCallIsDeniedWithoutRebuildingService()
    {
        using var fixture = new AccessFixture();
        fixture.State.SetMembership(CourseK, CourseRole.Assistant);
        var expiresAt = Now.AddMinutes(1);
        fixture.State.Grants.Add(new(ViewerId, CourseK, AccessActions.AuditEventsRead.Id, expiresAt));
        using var scope = fixture.Provider.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<ICourseAuditViewQueryService>();
        var beforeExpiry = await service.QueryAsync(new(CourseK));

        fixture.State.Clock.UtcNow = expiresAt;
        var atExpiry = await service.QueryAsync(new(CourseK));

        Assert.Multiple(() =>
        {
            Assert.That(beforeExpiry.Status, Is.EqualTo(CourseAuditViewQueryStatus.Ok));
            AssertDenied(atExpiry);
            Assert.That(fixture.State.MembershipCalls, Has.Count.EqualTo(2));
            Assert.That(fixture.State.Reads, Has.Count.EqualTo(1));
            Assert.That(fixture.State.Events, Has.Count.EqualTo(1));
        });
    }

    [Test]
    public async Task AccountBlockedAfterSuccessfulView_FreshTrustedContextDeniesNextCall()
    {
        using var fixture = new AccessFixture();
        fixture.State.SetMembership(CourseK, CourseRole.Teacher);
        using var scope = fixture.Provider.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<ICourseAuditViewQueryService>();
        var first = await service.QueryAsync(new(CourseK));

        fixture.State.Viewer = new(ViewerId.ToString("D"), AccountState.Blocked);
        var next = await service.QueryAsync(new(CourseK));

        Assert.Multiple(() =>
        {
            Assert.That(first.Status, Is.EqualTo(CourseAuditViewQueryStatus.Ok));
            AssertDenied(next);
            Assert.That(fixture.State.ContextCalls, Is.EqualTo(2));
            Assert.That(fixture.State.MembershipCalls, Has.Count.EqualTo(1));
            Assert.That(fixture.State.Reads, Has.Count.EqualTo(1));
            Assert.That(fixture.State.Events, Has.Count.EqualTo(1));
        });
    }

    [Test]
    public async Task HostAdministratorAccountWithoutCourseMembership_HasNoGlobalBypass()
    {
        using var fixture = new AccessFixture();
        fixture.State.SetMembership(CourseK, CourseRole.Teacher);
        // OtherAccountId represents an account the host considers an administrator.
        // SubjectRef deliberately carries no global-role privilege; the real course policy
        // must resolve this account's own course membership rather than reuse the teacher's.
        fixture.State.Viewer = new(OtherAccountId.ToString("D"), AccountState.Active);
        using var scope = fixture.Provider.CreateScope();

        var result = await scope.ServiceProvider.GetRequiredService<ICourseAuditViewQueryService>().QueryAsync(new(CourseK));

        Assert.Multiple(() =>
        {
            AssertDenied(result);
            Assert.That(fixture.State.MembershipCalls, Is.EqualTo(new[] { (OtherAccountId, CourseK) }));
            Assert.That(fixture.State.Reads, Is.Empty);
            Assert.That(fixture.State.Events, Is.Empty);
        });
    }

    [Test]
    public async Task CurrentMembershipProviderFailure_DeniesBeforeValidationAndStorage()
    {
        using var fixture = new AccessFixture();
        fixture.State.SetMembership(CourseK, CourseRole.Teacher);
        fixture.State.MembershipFailure = new InvalidOperationException("synthetic-membership-provider-failure");
        using var scope = fixture.Provider.CreateScope();

        var result = await scope.ServiceProvider.GetRequiredService<ICourseAuditViewQueryService>()
            .QueryAsync(new(CourseK, PageSize: "invalid-filter"));

        Assert.Multiple(() =>
        {
            AssertDenied(result);
            Assert.That(result.ToString(), Does.Not.Contain("synthetic-membership-provider-failure"));
            Assert.That(fixture.State.MembershipCalls, Has.Count.EqualTo(1));
            Assert.That(fixture.State.Reads, Is.Empty);
            Assert.That(fixture.State.Events, Is.Empty);
        });
    }

    [Test]
    public async Task TrustedViewContextProviderFailure_DeniesWithoutReadingMembershipOrStorage()
    {
        using var fixture = new AccessFixture();
        fixture.State.ContextFailure = new InvalidOperationException("synthetic-context-provider-failure");
        using var scope = fixture.Provider.CreateScope();

        var result = await scope.ServiceProvider.GetRequiredService<ICourseAuditViewQueryService>().QueryAsync(new(CourseK));

        Assert.Multiple(() =>
        {
            AssertDenied(result);
            Assert.That(result.ToString(), Does.Not.Contain("synthetic-context-provider-failure"));
            Assert.That(fixture.State.MembershipCalls, Is.Empty);
            Assert.That(fixture.State.Reads, Is.Empty);
            Assert.That(fixture.State.Events, Is.Empty);
        });
    }

    [Test]
    public async Task RealNormalizerPageCoreAndWriter_KeepViewerIdentitySeparateFromRecordFilters()
    {
        using var fixture = new AccessFixture();
        fixture.State.SetMembership(CourseK, CourseRole.Teacher);
        fixture.State.Rows.Add((CourseK, Row("15151515-1515-4515-8515-151515151521", Now.AddHours(-1))));
        fixture.State.Rows.Add((CourseK, Row("15151515-1515-4515-8515-151515151522", Now.AddHours(-2))));
        fixture.State.Rows.Add((CourseL, Row("15151515-1515-4515-8515-151515151523", Now.AddHours(-1))));
        using var scope = fixture.Provider.CreateScope();

        var result = await scope.ServiceProvider.GetRequiredService<ICourseAuditViewQueryService>().QueryAsync(new(
            CourseK, Type: AuditEventTypes.AuditEventsViewed, Outcome: "success", ActorId: FilterActorId.ToString("D"),
            From: "2026-12-02T13:00:00+01:00", To: "2026-12-03T13:00:00+01:00",
            CorrelationId: "historic-filter", PageSize: "1"));

        Assert.That(result.Status, Is.EqualTo(CourseAuditViewQueryStatus.Ok));
        var page = result.Page!;
        var read = fixture.State.Reads.Single();
        var recorded = fixture.State.Events.Single();
        Assert.Multiple(() =>
        {
            Assert.That(scope.ServiceProvider.GetRequiredService<ITrustedAuditWriter>(), Is.TypeOf<AuditWriter>());
            Assert.That(read.ActorId, Is.EqualTo(FilterActorId));
            Assert.That(read.CorrelationId, Is.EqualTo("historic-filter"));
            Assert.That(read.From, Is.EqualTo(Now.AddDays(-1)));
            Assert.That(read.To, Is.EqualTo(Now));
            Assert.That(read.Page, Is.EqualTo(1));
            Assert.That(page.Items, Has.Count.EqualTo(1));
            Assert.That(page.Items[0].Id, Is.EqualTo(Guid.Parse("15151515-1515-4515-8515-151515151521")));
            Assert.That(page.HasNextPage, Is.True);
            Assert.That(recorded.EventType, Is.EqualTo(AuditEventTypes.AuditEventsViewed));
            Assert.That(recorded.Outcome, Is.EqualTo(AuditOutcome.Success));
            Assert.That(recorded.ActorKind, Is.EqualTo(AuditActorKind.User));
            Assert.That(recorded.ActorId, Is.EqualTo(ViewerId));
            Assert.That(recorded.CorrelationId, Is.EqualTo("view-request-20261203"));
            Assert.That(recorded.CourseId, Is.EqualTo(CourseK));
            Assert.That(recorded.ResourceType, Is.EqualTo(AuditResourceTypes.Course));
            Assert.That(recorded.ResourceId, Is.EqualTo(CourseK.ToString("D")));
            Assert.That(recorded.OccurredAt, Is.EqualTo(Now));
            Assert.That(recorded.Details, Is.EquivalentTo(new Dictionary<string, string>
            {
                ["filterFrom"] = "2026-12-02T12:00:00.0000000Z",
                ["filterTo"] = "2026-12-03T12:00:00.0000000Z",
                ["filterType"] = AuditEventTypes.AuditEventsViewed,
                ["filterOutcome"] = "success",
                ["resultCount"] = "1"
            }));
            Assert.That(fixture.State.Trace, Is.EqualTo(new[] { "read", "append" }));
        });
    }

    [Test]
    public async Task AuthorizedInvalidFilter_UsesRealNormalizerAndDoesNotReadOrRecordView()
    {
        using var fixture = new AccessFixture();
        fixture.State.SetMembership(CourseK, CourseRole.Teacher);
        using var scope = fixture.Provider.CreateScope();

        var result = await scope.ServiceProvider.GetRequiredService<ICourseAuditViewQueryService>()
            .QueryAsync(new(CourseK, PageSize: "0"));

        Assert.Multiple(() =>
        {
            Assert.That(result.Status, Is.EqualTo(CourseAuditViewQueryStatus.Invalid));
            Assert.That(result.Page, Is.Null);
            Assert.That(result.Errors, Is.EqualTo(new[]
            {
                new CourseAuditQueryError(CourseAuditQueryField.PageSize, CourseAuditQueryErrorCode.OutOfRange)
            }));
            Assert.That(fixture.State.MembershipCalls, Has.Count.EqualTo(1));
            Assert.That(fixture.State.Reads, Is.Empty);
            Assert.That(fixture.State.Events, Is.Empty);
        });
    }

    [Test]
    public async Task ReadAdapterFailure_WithholdsPageAndDoesNotRecordSuccessfulView()
    {
        using var fixture = new AccessFixture();
        fixture.State.SetMembership(CourseK, CourseRole.Teacher);
        fixture.State.ReadFailure = new InvalidOperationException("synthetic-read-adapter-failure");
        using var scope = fixture.Provider.CreateScope();

        var result = await scope.ServiceProvider.GetRequiredService<ICourseAuditViewQueryService>().QueryAsync(new(CourseK));

        Assert.Multiple(() =>
        {
            Assert.That(result.Status, Is.EqualTo(CourseAuditViewQueryStatus.Unavailable));
            Assert.That(result.Page, Is.Null);
            Assert.That(result.Errors, Is.Empty);
            Assert.That(result.ToString(), Does.Not.Contain("synthetic-read-adapter-failure"));
            Assert.That(fixture.State.Reads, Has.Count.EqualTo(1));
            Assert.That(fixture.State.Events, Is.Empty);
            Assert.That(fixture.State.AppendAttempts, Is.Zero);
        });
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task ViewAppendUnavailableAfterRead_RealWriterWithholdsPage(bool throwFromStore)
    {
        using var fixture = new AccessFixture();
        fixture.State.SetMembership(CourseK, CourseRole.Teacher);
        fixture.State.Rows.Add((CourseK, Row("15151515-1515-4515-8515-151515151524", Now.AddMinutes(-1))));
        fixture.State.AppendUnavailable = true;
        fixture.State.ThrowFromStore = throwFromStore;
        using var scope = fixture.Provider.CreateScope();

        var result = await scope.ServiceProvider.GetRequiredService<ICourseAuditViewQueryService>().QueryAsync(new(CourseK));

        Assert.Multiple(() =>
        {
            Assert.That(result.Status, Is.EqualTo(CourseAuditViewQueryStatus.Unavailable));
            Assert.That(result.Page, Is.Null);
            Assert.That(result.Errors, Is.Empty);
            Assert.That(result.ToString(), Does.Not.Contain("synthetic-append-adapter-failure"));
            Assert.That(fixture.State.Reads, Has.Count.EqualTo(1));
            Assert.That(fixture.State.AppendAttempts, Is.EqualTo(1));
            Assert.That(fixture.State.Events, Is.Empty);
            Assert.That(fixture.State.Trace, Is.EqualTo(new[] { "read", "append" }));
        });
    }

    [Test]
    public void ProtectedComposition_PublishesOnlyProtectedPort_AndIsScopedIdempotentAndStrictlyValid()
    {
        using var fixture = new AccessFixture();
        fixture.Services.AddCourseAuditViewQueries();
        using var secondProvider = fixture.Services.BuildServiceProvider(StrictOptions);
        using var firstScope = secondProvider.CreateScope();
        using var secondScope = secondProvider.CreateScope();
        var first = firstScope.ServiceProvider.GetRequiredService<ICourseAuditViewQueryService>();
        var second = secondScope.ServiceProvider.GetRequiredService<ICourseAuditViewQueryService>();

        Assert.Multiple(() =>
        {
            Assert.That(fixture.Services.Count(item => item.ServiceType == typeof(ICourseAuditViewQueryService)), Is.EqualTo(1));
            Assert.That(fixture.Services.Count(item => item.ServiceType == typeof(ICourseAuditViewContextProvider)), Is.EqualTo(1));
            Assert.That(fixture.Services.Count(item => item.ServiceType == typeof(ICourseAuditEventReader)), Is.EqualTo(1));
            Assert.That(fixture.Services.Count(item => item.ServiceType == typeof(CourseAuditQueryService)), Is.EqualTo(1));
            Assert.That(fixture.Services.Count(item => item.ServiceType == typeof(CourseAuditQueryNormalizer)), Is.EqualTo(1));
            Assert.That(fixture.Services.Single(item => item.ServiceType == typeof(ICourseAuditViewQueryService)).Lifetime,
                Is.EqualTo(ServiceLifetime.Scoped));
            Assert.That(fixture.Services.Any(item => item.ServiceType == typeof(ICourseAuditQueryService)), Is.False);
            Assert.That(firstScope.ServiceProvider.GetService<ICourseAuditQueryService>(), Is.Null);
            Assert.That(first, Is.TypeOf<CourseAuditViewQueryService>());
            Assert.That(typeof(CourseAuditViewQueryService).IsNotPublic, Is.True);
            Assert.That(typeof(ICourseAuditViewContextProvider).IsNotPublic, Is.True);
            Assert.That(firstScope.ServiceProvider.GetRequiredService<ICourseAuditViewQueryService>(), Is.SameAs(first));
            Assert.That(second, Is.Not.SameAs(first));
            Assert.That(firstScope.ServiceProvider.GetRequiredService<ICourseAuditViewContextProvider>(),
                Is.Not.SameAs(secondScope.ServiceProvider.GetRequiredService<ICourseAuditViewContextProvider>()));
            Assert.That(firstScope.ServiceProvider.GetRequiredService<ITrustedAuditWriter>(),
                Is.Not.SameAs(secondScope.ServiceProvider.GetRequiredService<ITrustedAuditWriter>()));
            Assert.That(firstScope.ServiceProvider.GetRequiredService<CourseAuditQueryService>(),
                Is.Not.SameAs(secondScope.ServiceProvider.GetRequiredService<CourseAuditQueryService>()));
            Assert.That(firstScope.ServiceProvider.GetRequiredService<CourseAuditQueryNormalizer>(),
                Is.SameAs(secondScope.ServiceProvider.GetRequiredService<CourseAuditQueryNormalizer>()));
            Assert.That(firstScope.ServiceProvider.GetRequiredService<CourseAuditReadPolicy>(),
                Is.SameAs(secondScope.ServiceProvider.GetRequiredService<CourseAuditReadPolicy>()));
            Assert.Throws<InvalidOperationException>(() => secondProvider.GetRequiredService<ICourseAuditViewQueryService>());
        });
    }

    [Test]
    public void ProtectedComposition_RejectsAlreadyPublishedUnprotectedQueryPortAtConfigurationTime()
    {
        var services = new ServiceCollection();
        services.AddScoped<ICourseAuditQueryService, CourseAuditQueryService>();

        var exception = Assert.Throws<InvalidOperationException>(() => services.AddCourseAuditViewQueries());

        Assert.Multiple(() =>
        {
            Assert.That(exception!.Message, Does.Contain(nameof(ICourseAuditQueryService)));
            Assert.That(services.Any(item => item.ServiceType == typeof(ICourseAuditViewQueryService)), Is.False);
        });
    }

    private static ServiceProviderOptions StrictOptions => new() { ValidateScopes = true, ValidateOnBuild = true };

    private static void AssertDenied(CourseAuditViewQueryResult result)
    {
        Assert.That(result.Status, Is.EqualTo(CourseAuditViewQueryStatus.Forbidden));
        Assert.That(result.Page, Is.Null);
        Assert.That(result.Errors, Is.Empty);
    }

    private static CourseAuditEventDto Row(string id, DateTimeOffset occurredAt) => new(
        Guid.Parse(id), occurredAt, AuditEventTypes.AuditEventsViewed, AuditOutcome.Success, AuditActorKind.User,
        FilterActorId, "course", CourseK.ToString("D"), "historic-filter");

    private sealed class AccessFixture : IDisposable
    {
        public Scenario State { get; } = new();
        public ServiceCollection Services { get; } = new();
        public ServiceProvider Provider { get; }

        public AccessFixture()
        {
            // Register the real S-08 policy through its public module hook before Access
            // freezes its registry. Persistence supplies its real no-ambient context; no
            // database is opened because both storage adapters are replaced below.
            Services.AddAudit();
            Services.AddAuditPersistence(null);
            Services.AddSingleton(State);
            Services.AddSingleton<TimeProvider>(State.Clock);
            Services.AddSingleton<IMembershipReader, CurrentEffectiveMemberships>();
            Services.AddAccessControl();
            Services.AddCourseAuditViewQueries();
            Services.Replace(ServiceDescriptor.Scoped<ICourseAuditViewContextProvider, TrustedViewContexts>());
            Services.Replace(ServiceDescriptor.Scoped<ICourseAuditEventReader, InMemoryReadAdapter>());
            Services.Replace(ServiceDescriptor.Scoped<IAuditEventStore, InMemoryAuditStore>());
            Services.Replace(ServiceDescriptor.Scoped<AuditWriter>(provider => new AuditWriter(
                provider.GetRequiredService<AuditDraftValidator>(),
                provider.GetRequiredService<IAuditContextProvider>(),
                provider.GetRequiredService<IAuditEventStore>(),
                provider.GetRequiredService<TimeProvider>())));
            Services.Replace(ServiceDescriptor.Scoped<ITrustedAuditWriter>(provider => provider.GetRequiredService<AuditWriter>()));
            Provider = Services.BuildServiceProvider(StrictOptions);
        }

        public void Dispose() => Provider.Dispose();
    }

    private sealed class Scenario
    {
        public MutableServerClock Clock { get; } = new(Now);
        public SubjectRef Viewer { get; set; } = new(ViewerId.ToString("D"), AccountState.Active);
        public int ContextCalls { get; set; }
        public Dictionary<(Guid AccountId, Guid CourseId), CourseMembership> Memberships { get; } = [];
        public List<EffectiveGrant> Grants { get; } = [];
        public List<(Guid AccountId, Guid CourseId)> MembershipCalls { get; } = [];
        public List<(Guid CourseId, CourseAuditEventDto Row)> Rows { get; } = [];
        public List<NormalizedCourseAuditQuery> Reads { get; } = [];
        public List<AuditEvent> Events { get; } = [];
        public List<string> Trace { get; } = [];
        public Exception? ContextFailure { get; set; }
        public Exception? MembershipFailure { get; set; }
        public Exception? ReadFailure { get; set; }
        public bool AppendUnavailable { get; set; }
        public bool ThrowFromStore { get; set; }
        public int AppendAttempts { get; set; }

        public void SetMembership(Guid courseId, CourseRole role, IReadOnlySet<string>? actions = null) =>
            Memberships[(ViewerId, courseId)] = new(ViewerId, courseId, role, MembershipStatus.Active,
                actions ?? new HashSet<string>(StringComparer.Ordinal));
    }

    private sealed record EffectiveGrant(Guid AccountId, Guid CourseId, string Action, DateTimeOffset ExpiresAt, bool Revoked = false);

    private sealed class MutableServerClock(DateTimeOffset utcNow) : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = utcNow;
        public override DateTimeOffset GetUtcNow() => UtcNow;
    }

    private sealed class TrustedViewContexts(Scenario state) : ICourseAuditViewContextProvider
    {
        public ValueTask<CourseAuditViewContext?> GetCurrentAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            state.ContextCalls++;
            if (state.ContextFailure is not null)
                throw state.ContextFailure;
            return ValueTask.FromResult<CourseAuditViewContext?>(new(state.Viewer, "view-request-20261203"));
        }
    }

    // Models only the public IMembershipReader guarantee: every call returns current
    // effective grants, excluding revoked grants and expiry at the server UTC boundary.
    private sealed class CurrentEffectiveMemberships(Scenario state) : IMembershipReader
    {
        public ValueTask<CourseMembership?> GetAsync(Guid accountId, Guid courseId, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            state.MembershipCalls.Add((accountId, courseId));
            if (state.MembershipFailure is not null)
                throw state.MembershipFailure;
            if (!state.Memberships.TryGetValue((accountId, courseId), out var membership))
                return ValueTask.FromResult<CourseMembership?>(null);

            var effectiveGrants = state.Grants.Where(item => item.AccountId == accountId && item.CourseId == courseId
                && !item.Revoked && item.ExpiresAt > state.Clock.GetUtcNow()).ToArray();
            if (effectiveGrants.Length == 0)
                return ValueTask.FromResult<CourseMembership?>(membership);
            var currentActions = new HashSet<string>(membership.DelegatedActions, StringComparer.Ordinal);
            foreach (var grant in effectiveGrants)
                currentActions.Add(grant.Action);
            return ValueTask.FromResult<CourseMembership?>(membership with { DelegatedActions = currentActions });
        }
    }

    private sealed class InMemoryReadAdapter(Scenario state) : ICourseAuditEventReader
    {
        public Task<IReadOnlyList<CourseAuditEventDto>> ReadPageAsync(
            NormalizedCourseAuditQuery query, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            state.Trace.Add("read");
            state.Reads.Add(query);
            if (state.ReadFailure is not null)
                throw state.ReadFailure;
            IReadOnlyList<CourseAuditEventDto> rows = state.Rows
                .Where(item => item.CourseId == query.CourseId)
                .Select(item => item.Row)
                .Where(item => item.OccurredAt >= query.From && item.OccurredAt < query.To)
                .Where(item => query.EventType is null || item.EventType == query.EventType)
                .Where(item => query.Outcome is null || item.Outcome == query.Outcome)
                .Where(item => query.ActorId is null || item.ActorId == query.ActorId)
                .Where(item => query.CorrelationId is null || item.CorrelationId == query.CorrelationId)
                .OrderByDescending(item => item.OccurredAt).ThenByDescending(item => item.Id)
                .Skip(query.Offset).Take(query.PageSize + 1).ToArray();
            return Task.FromResult(rows);
        }
    }

    private sealed class InMemoryAuditStore(Scenario state) : IAuditEventStore
    {
        public Task<AuditAppendStatus> AppendAsync(AuditEvent record, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            state.Trace.Add("append");
            state.AppendAttempts++;
            if (state.ThrowFromStore)
                throw new InvalidOperationException("synthetic-append-adapter-failure");
            if (state.AppendUnavailable)
                return Task.FromResult(AuditAppendStatus.Unavailable);
            var existing = state.Events.SingleOrDefault(item => item.Id == record.Id);
            if (existing is not null)
                return Task.FromResult(existing.HasSameContentAs(record) ? AuditAppendStatus.AlreadyPresent : AuditAppendStatus.Conflict);
            state.Events.Add(record);
            return Task.FromResult(AuditAppendStatus.Appended);
        }

        public Task<AuditEventReadResult> FindAsync(Guid id, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var record = state.Events.SingleOrDefault(item => item.Id == id);
            return Task.FromResult<AuditEventReadResult>(record is null
                ? new AuditEventReadResult.NotFound() : new AuditEventReadResult.Found(record));
        }
    }
}
