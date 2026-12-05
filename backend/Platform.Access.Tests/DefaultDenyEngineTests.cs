using Platform.Access.Application.Options;
using Platform.Access.Application.Services;
using Platform.Access.Domain.Constants;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Access.Tests.Support;
using NUnit.Framework;
using Platform.Access.Contracts;
using Platform.Access.Infrastructure.Policies;

namespace Platform.Access.Tests;

[TestFixture]
[Property("RequirementId", "ACC-05")]
public class DefaultDenyEngineTests
{
    private static readonly string LabRead = AccessActions.LabRead.Id;

    private sealed class CancellationAwareAuditWriter : IAccessAuditWriter
    {
        public TaskCompletionSource WriteStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource CancellationObserved { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async ValueTask WriteAsync(
            AccessRequest request,
            AccessDecision decision,
            CancellationToken cancellationToken = default)
        {
            WriteStarted.TrySetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                CancellationObserved.TrySetResult();
                await ValueTask.FromCanceled(cancellationToken);
            }
        }
    }

    private sealed class SingleActionCatalog(ActionDefinition definition) : IActionCatalog
    {
        public bool Contains(string action) =>
            string.Equals(action, definition.Id, StringComparison.Ordinal);

        public bool TryGet(string action, out ActionDefinition? found)
        {
            found = Contains(action) ? definition : null;
            return found is not null;
        }

        public IReadOnlyCollection<ActionDefinition> Definitions => [definition];
    }

    public static IEnumerable<string> InvalidActions() =>
    [
        "",
        " ",
        "Lab.Create",
        "lab.create ",
        " lab.read",
        "lab.read\n",
        "lab.read\r\n",
        "lab.read\0",
        "lab..read",
        "lab",
        "lab/read",
        "../etc/passwd",
        "lab.read'--",
        "<script>",
        "ｌａｂ.ｒｅａｄ",
        "lаb.read",
        "lab.create",
        new string('a', 10_000),
    ];

    [TestCaseSource(nameof(InvalidActions))]
    public async Task ACC05_InvalidOrUnknownAction_DeniedAsUnknownAction(string action)
    {
        var fx = new EngineFixture().WithPermitAllPolicies();

        var decision = await fx.Engine().DecideAsync(
            AccessRequestBuilder.Default().WithAction(action).Build());

        Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Deny));
        Assert.That(decision.DenialReason, Is.EqualTo(AccessDenialReason.UnknownAction));
    }

    [Test]
    public async Task ACC05_NullAction_DeniedAsUnknownAction()
    {
        var fx = new EngineFixture().WithPermitAllPolicies();
        var request = new AccessRequest(new SubjectRef("s", AccountState.Active), null!, null, "c");

        var decision = await fx.Engine().DecideAsync(request);

        Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Deny));
        Assert.That(decision.DenialReason, Is.EqualTo(AccessDenialReason.UnknownAction));
    }

    [Test]
    public async Task ACC05_NullRequest_DeniedWithGeneratedCorrelationId()
    {
        var fx = new EngineFixture().WithPermitAllPolicies();

        var decision = await fx.Engine().DecideAsync(null!);

        Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Deny));
        Assert.That(string.IsNullOrWhiteSpace(decision.CorrelationId), Is.False);
    }

    [Test]
    public async Task ACC05_CourseActionWithoutResource_DeniedAsPolicyError()
    {
        var decision = await DecideWithDefinition(
            new ActionDefinition("test.course.read", ActionScope.Course, "laboratory", false),
            resource: null);

        Assert.That(decision.DenialReason, Is.EqualTo(AccessDenialReason.PolicyError));
    }

    [Test]
    public async Task ACC05_NonCourseActionWithResource_DeniedAsPolicyError()
    {
        var decision = await DecideWithDefinition(
            new ActionDefinition("test.account.read", ActionScope.Authenticated, null, false),
            new ResourceRef("laboratory", "lab-1"));

        Assert.That(decision.DenialReason, Is.EqualTo(AccessDenialReason.PolicyError));
    }

    [Test]
    public async Task ACC05_UndefinedActionScope_DeniedAsPolicyError()
    {
        var decision = await DecideWithDefinition(
            new ActionDefinition("test.unknown.scope", (ActionScope)99, null, false),
            resource: null);

        Assert.That(decision.DenialReason, Is.EqualTo(AccessDenialReason.PolicyError));
    }

    [Test]
    public async Task ACC05_CorrelationId_IsSanitizedAndBoundedBeforeReturningDecision()
    {
        var fx = new EngineFixture();
        var correlationId = "bad\r\n" + new string('x', 70);

        var decision = await fx.Engine().DecideAsync(
            AccessRequestBuilder.Default().WithAction("unknown.action")
                .WithCorrelationId(correlationId).Build());

        Assert.That(decision.CorrelationId, Is.EqualTo("bad__" + new string('x', 59)));
        Assert.That(decision.CorrelationId, Has.Length.EqualTo(64));
    }


    [Test]
    public async Task ACC05_KnownActionWithoutPolicy_DeniedAsNoPolicy()
    {
        var fx = new EngineFixture();

        var decision = await fx.Engine().DecideAsync(AccessRequestBuilder.Default().Build());

        Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Deny));
        Assert.That(decision.DenialReason, Is.EqualTo(AccessDenialReason.NoPolicy));
        Assert.That(decision.PolicyId, Is.Null);
    }

    [Test]
    public async Task ACC05_NoActionInCatalogWithoutPolicyIsEverAllowed_AllSubjectStates()
    {
        var fx = new EngineFixture();
        var engine = fx.Engine();
        SubjectRef?[] subjects =
        [
            null,
            new("s", AccountState.Active),
            new("admin", AccountState.Active, SystemRole.Administrator),
            new("s", AccountState.Blocked),
            new("s", AccountState.Archived),
            new("s", (AccountState)99),
        ];

        foreach (var definition in AccessActions.All)
        {
            foreach (var subject in subjects)
            {
                var decision = await engine.DecideAsync(
                    AccessRequestBuilder.Default().WithAction(definition.Id).WithSubject(subject).Build());

                Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Deny),
                    $"{definition.Id} / {subject?.State.ToString() ?? "anonymous"}");
            }
        }
    }

    [Test]
    public async Task ACC05_RemovedEvaluationActionIsDeniedAsUnknownAction()
    {
        var fixture = new EngineFixture();
        var request = AccessRequestBuilder.Default()
            .WithAction("evaluation.task.process")
            .WithSubject(new SubjectRef("admin", AccountState.Active, SystemRole.Administrator))
            .WithResource(null)
            .Build();

        var decision = await fixture.Engine().DecideAsync(request);

        Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Deny));
        Assert.That(decision.DenialReason, Is.EqualTo(AccessDenialReason.UnknownAction));
    }

    [Test]
    public async Task ACC05_RegistryReportsFoundButReturnsNull_DeniedAsNoPolicy()
    {
        var engine = EngineFixture.Build(new EngineFixture().Catalog, new TrueButNullRegistry(), new RecordingAuditWriter());

        var decision = await engine.DecideAsync(AccessRequestBuilder.Default().Build());

        Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Deny));
        Assert.That(decision.DenialReason, Is.EqualTo(AccessDenialReason.NoPolicy));
    }


    [Test]
    public async Task ACC05_AnonymousOnProtectedAction_DeniedAsUnauthenticated()
    {
        var policy = FakePolicy.Permit();
        var fx = new EngineFixture().WithPolicy(LabRead, policy);

        var decision = await fx.Engine().DecideAsync(AccessRequestBuilder.Default().Anonymous().Build());

        Assert.That(decision.DenialReason, Is.EqualTo(AccessDenialReason.Unauthenticated));
        Assert.That(policy.Calls, Is.EqualTo(0));
    }

    [TestCase(AccountState.Blocked)]
    [TestCase(AccountState.Archived)]
    [TestCase((AccountState)99)]
    public async Task ACC05_NonActiveAccount_DeniedEvenIfPolicyWouldPermit(AccountState state)
    {
        var policy = FakePolicy.Permit();
        var fx = new EngineFixture().WithPolicy(LabRead, policy);

        var decision = await fx.Engine().DecideAsync(AccessRequestBuilder.Default().WithState(state).Build());

        Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Deny));
        Assert.That(decision.DenialReason, Is.EqualTo(AccessDenialReason.AccountNotActive));
        Assert.That(policy.Calls, Is.EqualTo(0), "Politika se ne sme ni pozvati za neaktivan nalog.");
    }

    [Test]
    public async Task ACC05_PublicActionWithPermitPolicy_AllowedWithoutAuthentication()
    {
        var fx = new EngineFixture().WithPolicy(AccessActions.PublicInfoRead.Id, FakePolicy.Permit());

        var decision = await fx.Engine().DecideAsync(
            AccessRequestBuilder.Default().WithAction(AccessActions.PublicInfoRead.Id).Anonymous().WithResource(null).Build());

        Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Allow));
    }

    [TestCase(AccountState.Blocked)]
    [TestCase(AccountState.Archived)]
    public async Task ACC05_NonActiveAccountOnPublicAction_DecidedByPublicPolicy(AccountState state)
    {
        // Odluka prati analizu 8.1: uslov aktivnog naloga važi samo za nejavne akcije.
        var fx = new EngineFixture().WithPolicy(AccessActions.PublicInfoRead.Id, FakePolicy.Permit());

        var decision = await fx.Engine().DecideAsync(
            AccessRequestBuilder.Default().WithAction(AccessActions.PublicInfoRead.Id).WithState(state).WithResource(null).Build());

        Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Allow));
    }

    [Test]
    public async Task ACC05_PublicActionWithoutPolicy_StillDenied()
    {
        var fx = new EngineFixture();

        var decision = await fx.Engine().DecideAsync(
            AccessRequestBuilder.Default().WithAction(AccessActions.PublicInfoRead.Id).Anonymous().WithResource(null).Build());

        Assert.That(decision.DenialReason, Is.EqualTo(AccessDenialReason.NoPolicy));
    }


    [Test]
    public async Task ACC05_PolicyPermits_AllowedWithPolicyIdentityAndCorrelation()
    {
        var fx = new EngineFixture().WithPolicy(LabRead, new FakePolicy((_, _) => ValueTask.FromResult(true), "p-lab-read", "v7"));

        var decision = await fx.Engine().DecideAsync(
            AccessRequestBuilder.Default().WithCorrelationId("corr-42").Build());

        Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Allow));
        Assert.That(decision.DenialReason, Is.EqualTo(AccessDenialReason.None));
        Assert.That(decision.PolicyId, Is.EqualTo("p-lab-read"));
        Assert.That(decision.PolicyVersion, Is.EqualTo("v7"));
        Assert.That(decision.CorrelationId, Is.EqualTo("corr-42"));
    }

    [Test]
    public async Task ACC05_PolicyRefuses_Denied()
    {
        var fx = new EngineFixture().WithPolicy(LabRead, FakePolicy.Refuse());

        var decision = await fx.Engine().DecideAsync(AccessRequestBuilder.Default().Build());

        Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Deny));
        Assert.That(decision.DenialReason, Is.EqualTo(AccessDenialReason.PolicyDenied));
        Assert.That(decision.PolicyId, Is.EqualTo("fake-policy"));
        Assert.That(decision.PolicyVersion, Is.EqualTo("v1"));
    }

    [Test]
    public async Task ACC05_MissingCorrelationId_GeneratedServerSide()
    {
        var fx = new EngineFixture().WithPolicy(LabRead, FakePolicy.Permit());

        var decision = await fx.Engine().DecideAsync(AccessRequestBuilder.Default().WithCorrelationId("").Build());

        Assert.That(string.IsNullOrWhiteSpace(decision.CorrelationId), Is.False);
    }

    [Test]
    public async Task ACC05_PolicyChangedBetweenRequests_NoCachingOfDecisions()
    {
        var permit = true;
        var fx = new EngineFixture().WithPolicy(LabRead, new FakePolicy((_, _) => ValueTask.FromResult(permit)));
        var engine = fx.Engine();
        var request = AccessRequestBuilder.Default().Build();

        var first = await engine.DecideAsync(request);
        permit = false; // npr. nastavniku je ukinuta uloga
        var second = await engine.DecideAsync(request);

        Assert.That(first.Outcome, Is.EqualTo(AccessOutcome.Allow));
        Assert.That(second.Outcome, Is.EqualTo(AccessOutcome.Deny));
    }


    [Test]
    public async Task ACC05_PolicyThrowsSynchronously_DeniedAsPolicyError()
    {
        var fx = new EngineFixture().WithPolicy(LabRead, FakePolicy.Throwing());

        var decision = await fx.Engine().DecideAsync(AccessRequestBuilder.Default().Build());

        Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Deny));
        Assert.That(decision.DenialReason, Is.EqualTo(AccessDenialReason.PolicyError));
    }

    [Test]
    public async Task ACC05_PolicyFaultsAsynchronously_DeniedAsPolicyError()
    {
        var fx = new EngineFixture().WithPolicy(LabRead, FakePolicy.FaultedAsync());

        var decision = await fx.Engine().DecideAsync(AccessRequestBuilder.Default().Build());

        Assert.That(decision.DenialReason, Is.EqualTo(AccessDenialReason.PolicyError));
    }

    [Test]
    public async Task ACC05_PolicyReturnsCancelledTask_DeniedNotPropagated()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var fx = new EngineFixture().WithPolicy(LabRead,
            FakePolicy.Cancelled(cancellation.Token));

        var decision = await fx.Engine().DecideAsync(AccessRequestBuilder.Default().Build());

        Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Deny));
        Assert.That(decision.DenialReason, Is.EqualTo(AccessDenialReason.PolicyError));
    }

    [Test]
    public async Task ACC05_CallerCancellation_DeniedNotThrown()
    {
        var policyStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var policy = new FakePolicy(async (_, token) =>
        {
            policyStarted.SetResult();
            await Task.Delay(Timeout.Infinite, token);
            return true;
        });
        var fx = new EngineFixture().WithPolicy(LabRead, policy);
        using var cts = new CancellationTokenSource();

        var pending = fx.Engine(policyTimeout: TimeSpan.FromSeconds(10))
            .DecideAsync(AccessRequestBuilder.Default().Build(), cts.Token).AsTask();
        await policyStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cts.Cancel();
        var decision = await pending.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Deny));
        Assert.That(decision.DenialReason, Is.EqualTo(AccessDenialReason.PolicyError));
    }

    [Test]
    public async Task ACC05_AlreadyCancelledToken_DeniedNotThrown()
    {
        var fx = new EngineFixture().WithPolicy(LabRead, FakePolicy.Permit());
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var decision = await fx.Engine().DecideAsync(AccessRequestBuilder.Default().Build(), cts.Token);

        Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Deny));
    }

    [Test]
    public async Task ACC05_CooperativeSlowPolicy_TimesOutAsDeny()
    {
        var fx = new EngineFixture().WithPolicy(LabRead, FakePolicy.Cooperative());

        var decision = await fx.Engine(policyTimeout: TimeSpan.FromMilliseconds(100))
            .DecideAsync(AccessRequestBuilder.Default().Build());

        Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Deny));
        Assert.That(decision.DenialReason, Is.EqualTo(AccessDenialReason.PolicyError));
    }

    [Test]
    public async Task ACC05_PolicyIgnoringCancellation_StillReturnsDenyWithinTimeout()
    {
        var fx = new EngineFixture().WithPolicy(LabRead, FakePolicy.NeverCompletes());
        var decision = await fx.Engine(policyTimeout: TimeSpan.FromMilliseconds(150))
            .DecideAsync(AccessRequestBuilder.Default().Build()).AsTask().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Deny));
    }

    [Test]
    public async Task ACC05_CatalogThrows_DeniedAsPolicyError()
    {
        var engine = EngineFixture.Build(new ThrowingCatalog(), new EngineFixture().Registry, new RecordingAuditWriter());

        var decision = await engine.DecideAsync(AccessRequestBuilder.Default().Build());

        Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Deny));
        Assert.That(decision.DenialReason, Is.EqualTo(AccessDenialReason.PolicyError));
    }

    [Test]
    public async Task ACC05_RegistryThrows_DeniedAsPolicyError()
    {
        var engine = EngineFixture.Build(new EngineFixture().Catalog, new ThrowingRegistry(), new RecordingAuditWriter());

        var decision = await engine.DecideAsync(AccessRequestBuilder.Default().Build());

        Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Deny));
        Assert.That(decision.DenialReason, Is.EqualTo(AccessDenialReason.PolicyError));
    }

    [Test]
    public async Task ACC05_PolicyIdentityThrows_DeniedAndDoesNotThrow()
    {
        var registry = new TestRegistry(new BrokenIdentityPolicy(() => "id", () => throw new InvalidOperationException()));
        var engine = EngineFixture.Build(new EngineFixture().Catalog, registry, new RecordingAuditWriter());

        var decision = await engine.DecideAsync(AccessRequestBuilder.Default().Build());

        Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Deny));
        Assert.That(decision.DenialReason, Is.EqualTo(AccessDenialReason.PolicyError));
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("   ")]
    public async Task ACC05_PolicyWithBlankId_DeniedEvenIfItPermits(string? blankId)
    {
        var registry = new TestRegistry(new BrokenIdentityPolicy(() => blankId!, () => "v1"));
        var engine = EngineFixture.Build(new EngineFixture().Catalog, registry, new RecordingAuditWriter());

        var decision = await engine.DecideAsync(AccessRequestBuilder.Default().Build());

        Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Deny));
    }


    [Test]
    public async Task ACC05_AuditThrows_AllowStaysAllow()
    {
        var fx = new EngineFixture().WithPolicy(LabRead, FakePolicy.Permit());

        var decision = await fx.Engine(audit: new ThrowingAuditWriter()).DecideAsync(AccessRequestBuilder.Default().Build());

        Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Allow));
    }

    [Test]
    public async Task ACC05_AuditThrows_DenyStaysDeny()
    {
        var fx = new EngineFixture();

        var decision = await fx.Engine(audit: new ThrowingAuditWriter()).DecideAsync(AccessRequestBuilder.Default().Build());

        Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Deny));
        Assert.That(decision.DenialReason, Is.EqualTo(AccessDenialReason.NoPolicy));
    }

    [Test]
    public async Task ACC05_AuditNeverCompletes_DecisionStillReturnedWithinTimeout()
    {
        var fx = new EngineFixture();
        var decision = await fx.Engine(auditTimeout: TimeSpan.FromMilliseconds(150), audit: new NeverCompletingAuditWriter())
            .DecideAsync(AccessRequestBuilder.Default().Build()).AsTask().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Deny));
    }

    [Test]
    public async Task ACC05_AuditTimeoutCancelsWriterOperationAndPreservesDenial()
    {
        var fx = new EngineFixture();
        var audit = new CancellationAwareAuditWriter();

        var decision = await fx.Engine(
                auditTimeout: TimeSpan.FromMilliseconds(100),
                audit: audit)
            .DecideAsync(AccessRequestBuilder.Default().Build());

        await audit.CancellationObserved.Task.WaitAsync(TimeSpan.FromSeconds(1));

        Assert.That(audit.WriteStarted.Task.IsCompleted, Is.True);
        Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Deny));
        Assert.That(decision.DenialReason, Is.EqualTo(AccessDenialReason.NoPolicy));
    }

    [Test]
    public async Task ACC05_EveryDecisionIsPassedToAudit_AlsoWhenCallerCancelled()
    {
        var fx = new EngineFixture().WithPolicy(LabRead, FakePolicy.Permit());
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var decision = await fx.Engine().DecideAsync(AccessRequestBuilder.Default().WithCorrelationId("corr-audit").Build(), cts.Token);

        Assert.That(fx.Audit.Entries.Count, Is.EqualTo(1));
        Assert.That(fx.Audit.Entries[0].Decision, Is.EqualTo(decision));
        Assert.That(fx.Audit.Entries[0].Decision.CorrelationId, Is.EqualTo("corr-audit"));
    }


    [TestCase(0)]
    [TestCase(-1)]
    [TestCase(4_294_967_295L)]
    public void ACC05_InvalidTimeoutOptions_ReturnConfigurationError(long milliseconds)
    {
        var timeout = TimeSpan.FromMilliseconds(milliseconds);
        Assert.That(new AccessDecisionOptions { PolicyTimeout = timeout }.Validate().Error?.Code,
            Is.EqualTo(AccessErrorCode.InvalidTimeout));
        Assert.That(new AccessDecisionOptions { AuditTimeout = timeout }.Validate().Error?.Code,
            Is.EqualTo(AccessErrorCode.InvalidTimeout));
    }

    [Test]
    public async Task ACC05_InvalidTimeoutOptions_DenyWithoutInvokingPolicy()
    {
        var policyCalled = false;
        var fx = new EngineFixture().WithPolicy(LabRead, new FakePolicy((_, _) =>
        {
            policyCalled = true;
            return ValueTask.FromResult(true);
        }));
        var engine = fx.Engine(policyTimeout: Timeout.InfiniteTimeSpan);

        var decision = await engine.DecideAsync(AccessRequestBuilder.Default().Build());

        Assert.That(decision.DenialReason, Is.EqualTo(AccessDenialReason.PolicyError));
        Assert.That(policyCalled, Is.False);
        Assert.That(fx.Audit.Entries, Has.Count.EqualTo(1));
    }

    [TestCase("catalog")]
    [TestCase("registry")]
    [TestCase("audit")]
    [TestCase("options")]
    public async Task ACC05_DirectConstructionWithMissingDependency_Denies(string missing)
    {
        var fixture = new EngineFixture().WithPolicy(LabRead, FakePolicy.Permit());
        var engine = new DefaultDenyAccessDecision(
            missing == "catalog" ? null : fixture.Catalog,
            missing == "registry" ? null : fixture.Registry,
            missing == "audit" ? null : fixture.Audit,
            missing == "options" ? null : new AccessDecisionOptions());

        var decision = await engine.DecideAsync(AccessRequestBuilder.Default().Build());

        Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Deny));
        Assert.That(decision.DenialReason, Is.EqualTo(AccessDenialReason.PolicyError));
        Assert.That(fixture.Audit.Entries, Has.Count.EqualTo(missing == "audit" ? 0 : 1));
    }

    private sealed class TestRegistry(Platform.Access.Contracts.IAccessPolicy policy)
        : Platform.Access.Contracts.IAccessPolicyRegistry
    {
        public bool TryGet(string action, out Platform.Access.Contracts.IAccessPolicy? found)
        {
            found = policy;
            return true;
        }
    }

    private static async Task<AccessDecision> DecideWithDefinition(
        ActionDefinition definition,
        ResourceRef? resource)
    {
        var catalog = new SingleActionCatalog(definition);
        var registry = new InMemoryAccessPolicyRegistry();
        registry.Register(definition.Id, FakePolicy.Permit());
        var engine = EngineFixture.Build(catalog, registry, new RecordingAuditWriter());
        var request = new AccessRequest(
            new SubjectRef("subject-1", AccountState.Active),
            definition.Id,
            resource,
            "scope-test");

        return await engine.DecideAsync(request);
    }
}
