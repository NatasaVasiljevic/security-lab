using Microsoft.Extensions.Logging.Abstractions;
using Platform.Access.Contracts;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Api.Modules.Access;

namespace Platform.Access.Tests;

[TestFixture]
public sealed class AttemptServiceAuthorizationTests
{
    public enum DecisionFailure
    {
        ThrowsOnInvocation,
        FaultedTask,
        DependencyCancelled,
        MissingDecision,
        PolicyError,
        Denied,
        RequestCancelledWithException,
        RequestCancelledWithAllow
    }

    [Test]
    public async Task AuthorizationFailureStopsAnswerAccess(
        [Values] DecisionFailure failure, [Values] bool updateDraft)
    {
        const string correlation = "acc04-authorization-boundary";
        using var cancellation = new CancellationTokenSource();
        var snapshot = new AttemptSnapshot(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), AttemptState.InProgress, 1);
        var ports = new AttemptPorts(snapshot);
        var decision = new DecisionStub(failure, cancellation);
        var service = new AttemptService(ports, ports, decision, ports, TimeProvider.System, NullLogger<AttemptService>.Instance);
        var update = updateDraft ? new UpdateDraftRequest("draft answer", snapshot.Version) : null;

        var result = await service.Execute(snapshot.OwnerId, snapshot.Id, update, correlation, cancellation.Token);

        var reason = failure switch
        {
            DecisionFailure.RequestCancelledWithException or DecisionFailure.RequestCancelledWithAllow => "REQUEST_CANCELLED",
            DecisionFailure.Denied => "ACCESS_DENIED",
            _ => "DECISION_UNAVAILABLE"
        };
        Assert.Multiple(() =>
        {
            Assert.That(decision.Calls, Is.EqualTo(1));
            Assert.That(result.Status, Is.EqualTo(404));
            Assert.That(result.Value, Is.Null);
            Assert.That(ports.AnswerReads, Is.Zero);
            Assert.That(ports.DraftWrites, Is.Zero);
            Assert.That(ports.AuditEntry?.Outcome, Is.EqualTo("DENY"));
            Assert.That(ports.AuditEntry?.Reason, Is.EqualTo(reason));
            Assert.That(ports.AuditEntry?.CorrelationId, Is.EqualTo(correlation));
        });
    }

    private sealed class DecisionStub(DecisionFailure failure, CancellationTokenSource caller) : IAccessDecision
    {
        public int Calls { get; private set; }

        public ValueTask<AccessDecision> DecideAsync(AccessRequest request, CancellationToken cancellationToken = default)
        {
            Calls++;
            if (failure is DecisionFailure.RequestCancelledWithException or DecisionFailure.RequestCancelledWithAllow)
                caller.Cancel();

            return failure switch
            {
                DecisionFailure.ThrowsOnInvocation => throw new InvalidOperationException("Decision failed"),
                DecisionFailure.FaultedTask => ValueTask.FromException<AccessDecision>(new InvalidOperationException("Decision failed")),
                DecisionFailure.DependencyCancelled => ValueTask.FromCanceled<AccessDecision>(new CancellationToken(true)),
                DecisionFailure.MissingDecision => ValueTask.FromResult<AccessDecision>(null!),
                DecisionFailure.PolicyError => ValueTask.FromResult(AccessDecision.Deny(AccessDenialReason.PolicyError, request.CorrelationId)),
                DecisionFailure.Denied => ValueTask.FromResult(AccessDecision.Deny(AccessDenialReason.PolicyDenied, request.CorrelationId)),
                DecisionFailure.RequestCancelledWithException => ValueTask.FromCanceled<AccessDecision>(cancellationToken),
                DecisionFailure.RequestCancelledWithAllow => ValueTask.FromResult(AccessDecision.Allow("test-policy", request.CorrelationId)),
                _ => throw new ArgumentOutOfRangeException(nameof(failure))
            };
        }
    }

    private sealed class AttemptPorts(AttemptSnapshot snapshot) : IAccountReader, IAttemptStore, ISecurityAudit
    {
        public int AnswerReads { get; private set; }
        public int DraftWrites { get; private set; }
        public SecurityEvent? AuditEntry { get; private set; }

        public ValueTask<PortResult<AccountSnapshot>> FindAccountAsync(Guid id, CancellationToken ct = default)
            => ValueTask.FromResult(PortResult<AccountSnapshot>.Found(new(snapshot.OwnerId, true)));

        public ValueTask<PortResult<AttemptSnapshot>> FindAttemptAsync(Guid id, CancellationToken ct = default)
            => ValueTask.FromResult(PortResult<AttemptSnapshot>.Found(snapshot));

        public ValueTask<PortResult<AttemptView>> ReadAnswerAsync(AttemptSnapshot attempt, CancellationToken ct = default)
        {
            AnswerReads++;
            return ValueTask.FromResult(PortResult<AttemptView>.Found(new(attempt.Id, "answer", attempt.Version)));
        }

        public ValueTask<WriteResult> UpdateDraftAuthorizedAsync(AttemptSnapshot attempt, int expectedVersion, string answer,
            Guid actor, string correlation, CancellationToken ct = default)
        {
            DraftWrites++;
            return ValueTask.FromResult(new WriteResult(WriteStatus.Updated, new(attempt.Id, answer, expectedVersion + 1)));
        }

        public ValueTask<AuditWriteStatus> WriteAsync(SecurityEvent entry, CancellationToken ct = default)
        {
            AuditEntry = entry;
            return ValueTask.FromResult(AuditWriteStatus.Recorded);
        }
    }
}
