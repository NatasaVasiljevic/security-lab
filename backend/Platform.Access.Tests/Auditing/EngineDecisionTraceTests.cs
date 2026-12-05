using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Platform.Access.Application.Options;
using Platform.Access.Composition;
using Platform.Access.Contracts;
using Platform.Access.Domain.Constants;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Access.Infrastructure.Auditing;
using Platform.Access.Infrastructure.Catalog;

namespace Platform.Access.Tests.Auditing;

[TestFixture]
[Property("RequirementId", "ACC-08")]
public sealed class EngineDecisionTraceTests
{
    private const string Action = "results.sensitive.read";
    private static readonly string SubjectId = Guid.Parse("3f2504e0-4f89-11d3-9a0c-0305e82c3301").ToString("D");

    private sealed class TracedPolicy(PolicyResult result) : IOutcomeAccessPolicy
    {
        public string Id => "elevated-grant.results.sensitive.read";
        public string Version => "v1";

        public ValueTask<bool> EvaluateAsync(
            AccessRequest request,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(result.Outcome == PolicyOutcome.Permit);

        public ValueTask<PolicyResult> EvaluateOutcomeAsync(
            AccessRequest request,
            CancellationToken cancellationToken) =>
            ValueTask.FromResult(result);
    }

    private sealed class TraceRecordingWriter : IAccessAuditWriter
    {
        public List<(AccessRequest Request, AccessDecision Decision, DecisionTrace? Trace, CancellationToken Token)> Writes { get; } = [];
        public bool WaitForCancellation { get; set; }
        public TaskCompletionSource CancellationObserved { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ValueTask WriteAsync(
            AccessRequest request,
            AccessDecision decision,
            CancellationToken cancellationToken = default)
        {
            Writes.Add((request, decision, null, cancellationToken));
            return ValueTask.CompletedTask;
        }

        public async ValueTask<AccessAuditWriteOutcome> WriteResultAsync(
            AccessRequest request,
            AccessDecision decision,
            DecisionTrace trace,
            CancellationToken cancellationToken = default)
        {
            Writes.Add((request, decision, trace, cancellationToken));
            if (!WaitForCancellation)
            {
                return AccessAuditWriteOutcome.Recorded;
            }

            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                CancellationObserved.TrySetResult();
                await ValueTask.FromCanceled(cancellationToken);
            }

            return AccessAuditWriteOutcome.Recorded;
        }
    }

    private sealed class TraceLogger : ILogger<DecisionTraceAccessAuditWriter>
    {
        public List<string> Messages { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Messages.Add(formatter(state, exception));
    }

    private sealed record Harness(
        ServiceProvider Provider,
        TraceRecordingWriter Inner,
        TraceLogger Logger,
        TracedPolicy Policy);

    [Test]
    public async Task EngineForwardsDeniedPolicyTraceAndPreservesDenialReason()
    {
        var trace = TraceWithSteps(17);
        var harness = CreateHarness(new PolicyResult(
            PolicyOutcome.Deny,
            AccessDenialReason.ContextMismatch,
            trace));
        using (harness.Provider)
        {
            var decision = await harness.Provider.GetRequiredService<IAccessDecision>()
                .DecideAsync(Request("corr\r\n" + new string('x', 70)));

            Assert.Multiple(() =>
            {
                Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Deny));
                Assert.That(decision.DenialReason, Is.EqualTo(AccessDenialReason.ContextMismatch));
                Assert.That(harness.Inner.Writes.Single().Trace, Is.SameAs(trace));
                Assert.That(harness.Inner.Writes.Single().Decision, Is.EqualTo(decision));
                Assert.That(harness.Logger.Messages.Single(), Does.Contain("outcome=Deny"));
                Assert.That(harness.Logger.Messages.Single(), Does.Contain("correlationId=corr__" + new string('x', 58)));
                Assert.That(harness.Logger.Messages.Single(), Does.Contain("rule.test.15=passed,truncated"));
                Assert.That(harness.Logger.Messages.Single(), Does.Not.Contain("rule.test.16"));
                Assert.That(harness.Logger.Messages.Single(), Does.Not.Contain("\r").And.Not.Contain("\n"));
            });
        }
    }

    [Test]
    public async Task EngineForwardsPrivilegedAllowTraceToAuditDecorator()
    {
        var trace = new DecisionTrace([new TraceStep("grant.holder", TraceResult.Passed)]);
        var harness = CreateHarness(new PolicyResult(PolicyOutcome.Permit, AccessDenialReason.None, trace));
        using (harness.Provider)
        {
            var decision = await harness.Provider.GetRequiredService<IAccessDecision>().DecideAsync(Request("allow-correlation"));

            Assert.Multiple(() =>
            {
                Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Allow));
                Assert.That(harness.Inner.Writes.Single().Trace, Is.SameAs(trace));
                Assert.That(harness.Logger.Messages.Single(), Does.Contain("access.privileged.allowed"));
                Assert.That(harness.Logger.Messages.Single(), Does.Contain("trace=grant.holder=passed"));
            });
        }
    }

    [TestCase(AccessDenialReason.PolicyDenied)]
    [TestCase(AccessDenialReason.NotPermitted)]
    [TestCase(AccessDenialReason.ContextMismatch)]
    [TestCase(AccessDenialReason.MissingAttribute)]
    [TestCase(AccessDenialReason.PolicyError)]
    public async Task EngineTraceForwardingPreservesExistingDenialCategories(AccessDenialReason reason)
    {
        var harness = CreateHarness(new PolicyResult(
            PolicyOutcome.Deny,
            reason,
            new DecisionTrace([new TraceStep("policy.result", TraceResult.Failed)])));
        using (harness.Provider)
        {
            var decision = await harness.Provider.GetRequiredService<IAccessDecision>()
                .DecideAsync(Request("denial-category"));

            Assert.That(decision.DenialReason, Is.EqualTo(reason));
            Assert.That(harness.Inner.Writes.Single().Trace, Is.Not.Null);
        }
    }

    [Test]
    public async Task EngineAuditTimeoutCancelsTheTraceAwareWriter()
    {
        var harness = CreateHarness(
            new PolicyResult(
                PolicyOutcome.Deny,
                AccessDenialReason.NotPermitted,
                new DecisionTrace([new TraceStep("grant.holder", TraceResult.Failed)])),
            auditTimeout: TimeSpan.FromMilliseconds(50));
        harness.Inner.WaitForCancellation = true;
        using (harness.Provider)
        {
            var decision = await harness.Provider.GetRequiredService<IAccessDecision>()
                .DecideAsync(Request("cancel-correlation"));
            await harness.Inner.CancellationObserved.Task.WaitAsync(TimeSpan.FromSeconds(1));

            Assert.That(decision.DenialReason, Is.EqualTo(AccessDenialReason.NotPermitted));
            Assert.That(harness.Inner.Writes.Single().Trace, Is.Not.Null);
            Assert.That(harness.Inner.Writes.Single().Token.CanBeCanceled, Is.True);
        }
    }

    private static Harness CreateHarness(PolicyResult result, TimeSpan? auditTimeout = null)
    {
        var inner = new TraceRecordingWriter();
        var logger = new TraceLogger();
        var policy = new TracedPolicy(result);
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(inner);
        services.AddSingleton(logger);
        services.AddSingleton(policy);
        services.AddSingleton<IAccessAuditWriter>(provider =>
            new DecisionTraceAccessAuditWriter(
                provider.GetRequiredService<TraceRecordingWriter>(),
                new InMemoryActionCatalog(),
                new DecisionTraceFormatter(),
                provider.GetRequiredService<TraceLogger>()));
        services.AddAccessPolicy<TracedPolicy>(Action);
        if (auditTimeout is { } timeout)
        {
            services.AddSingleton(new AccessDecisionOptions { AuditTimeout = timeout });
        }

        services.AddAccessControl();
        return new Harness(services.BuildServiceProvider(), inner, logger, policy);
    }

    private static AccessRequest Request(string correlationId) =>
        new(
            new SubjectRef(SubjectId, AccountState.Active, SystemRole.Administrator),
            Action,
            new ResourceRef("attempt", "attempt-9"),
            correlationId);

    private static DecisionTrace TraceWithSteps(int count) =>
        new(Enumerable.Range(0, count)
            .Select(index => new TraceStep($"rule.test.{index}", TraceResult.Passed))
            .ToArray());
}
