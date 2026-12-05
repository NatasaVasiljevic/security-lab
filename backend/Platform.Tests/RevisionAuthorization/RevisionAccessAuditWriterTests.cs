using Microsoft.Extensions.Logging;
using Moq;
using Platform.Access.Contracts;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Api.Security.RevisionAuthorization;
using Platform.Identity.Models.Audit;
using Platform.Audit.Contracts;
using Platform.Laboratories.Infrastructure.Persistence;

namespace Platform.Tests.RevisionAuthorization;

[TestFixture]
public sealed class RevisionAccessAuditWriterTests
{
    private static AccessRequest Request() => new(
        new SubjectRef(Guid.NewGuid().ToString(), AccountState.Active), RevisionActions.Approve,
        new ResourceRef("revision", Guid.NewGuid().ToString()), "server-result-323");
    private static AccessDecision Denied() => AccessDecision.Deny(AccessDenialReason.PolicyDenied, "server-result-323");

    private sealed class Harness
    {
        public Mock<ITrustedAuditWriter> Audit { get; } = new(MockBehavior.Strict);
        public Mock<IRevisionAuditContextProvider> Context { get; } = new(MockBehavior.Strict);
        public Mock<ILogger<RevisionAccessAuditWriter>> Logger { get; } = new();
        public List<(EventId Id, string Text, bool HasDiagnostic)> Alarms { get; } = [];
        public List<(EventId Id, string Text, bool HasDiagnostic)> Diagnostics { get; } = [];
        public RevisionAccessAuditWriter Writer { get; }

        public Harness(AuditWriteResult result, bool missingContext = false)
        {
            Context.Setup(x => x.GetContext()).Returns(missingContext
                ? new AuditMappingResult<AuditContext>.Failure(AuditRejectionCode.InvalidContext)
                : new AuditMappingResult<AuditContext>.Success(new AuditContext(AuditActor.Anonymous, "server-result-323")));
            Audit.Setup(x => x.WriteAsync(It.IsAny<AuditEventDraft>(), It.IsAny<AuditContext>(), It.IsAny<CancellationToken>()))
                .Returns(new ValueTask<AuditWriteResult>(result));
            Logger.Setup(x => x.Log(It.IsAny<LogLevel>(), It.IsAny<EventId>(), It.IsAny<It.IsAnyType>(),
                    It.IsAny<Exception?>(), It.IsAny<Func<It.IsAnyType, Exception?, string>>()))
                .Callback(new InvocationAction(call =>
                {
                    var state = call.Arguments[2];
                    Assert.That(call.Arguments[4], Is.AssignableTo<Delegate>());
                    var formatter = (Delegate)call.Arguments[4]!;
                    var fields = state is IEnumerable<KeyValuePair<string, object?>> values
                        ? string.Join(" ", values.Select(x => $"{x.Key}={x.Value}")) : "";
                    var entries = (EventId)call.Arguments[1]! == AccessAuditEventIds.Lost ? Alarms : Diagnostics;
                    entries.Add(((EventId)call.Arguments[1]!,
                        $"{formatter.DynamicInvoke(state, call.Arguments[3])} {fields}", call.Arguments[3] is not null));
                }));
            Writer = new RevisionAccessAuditWriter(Audit.Object, Context.Object, Logger.Object);
        }
    }

    [Test]
    public async Task WriteResult_DeniedAction_ReturnsRecordedAndWritesExpectedContext()
    {
        // Arrange
        var recorded = AuditWriteResult.Recorded(Guid.NewGuid());
        var setup = new Harness(recorded);

        // Act
        var result = await setup.Writer.WriteResultAsync(Request(), Denied());

        // Assert
        Assert.That(result, Is.EqualTo(recorded));
        setup.Audit.Verify(x => x.WriteAsync(
            It.Is<AuditEventDraft>(d => d.EventType == AuditEventTypes.AccessDenied && d.Outcome == AuditOutcome.Denied),
            It.Is<AuditContext>(c => c.Actor == AuditActor.Anonymous && c.CorrelationId == "server-result-323"),
            It.IsAny<CancellationToken>()), Times.Once());
    }

    [TestCase(AuditWriteStatus.Rejected)]
    [TestCase(AuditWriteStatus.Unavailable)]
    public async Task WriteResult_WriterRefuses_ReturnsTheExactFailure(AuditWriteStatus status)
    {
        // Arrange
        var failure = status == AuditWriteStatus.Rejected
            ? AuditWriteResult.Rejected(AuditRejectionCode.InvalidDetailValue) : AuditWriteResult.Unavailable();
        var setup = new Harness(failure);

        // Act
        var result = await setup.Writer.WriteResultAsync(Request(), Denied());

        // Assert
        Assert.That(result, Is.EqualTo(failure));
    }

    [Test]
    public async Task WriteResult_MissingContext_RejectsWithoutCallingWriter()
    {
        // Arrange
        var setup = new Harness(AuditWriteResult.Recorded(Guid.NewGuid()), missingContext: true);

        // Act
        var result = await setup.Writer.WriteResultAsync(Request(), Denied());

        // Assert
        Assert.That(result, Is.EqualTo(AuditWriteResult.Rejected(AuditRejectionCode.InvalidContext)));
        setup.Audit.VerifyNoOtherCalls();
    }

    [TestCase("rejected")]
    [TestCase("unavailable")]
    [TestCase("faulted")]
    public async Task Write_ProviderFailure_LogsOneLostAuditAlarmWithoutSensitiveDiagnostic(string failure)
    {
        // Arrange
        var setup = new Harness(failure == "rejected"
            ? AuditWriteResult.Rejected(AuditRejectionCode.InvalidContext) : AuditWriteResult.Unavailable());
        if (failure == "faulted")
            setup.Audit.Setup(x => x.WriteAsync(It.IsAny<AuditEventDraft>(), It.IsAny<AuditContext>(), It.IsAny<CancellationToken>()))
                .Returns(() => new ValueTask<AuditWriteResult>(FaultedWriteAsync()));

        // Act
        await setup.Writer.WriteAsync(Request(), Denied());

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(setup.Alarms, Has.Count.EqualTo(1));
            Assert.That(setup.Alarms[0].Id, Is.EqualTo(AccessAuditEventIds.Lost));
            Assert.That(setup.Alarms[0].Text, Does.Contain("server-result-323").And.Not.Contain("provider-sensitive-content"));
            Assert.That(setup.Alarms[0].HasDiagnostic, Is.False);
        });
    }

    [TestCase(true, RevisionActions.Approve)]
    [TestCase(false, "laboratory.read")]
    public async Task Write_NonApplicableDecision_SkipsContextAndWriter(bool allowed, string action)
    {
        // Arrange
        var setup = new Harness(AuditWriteResult.Recorded(Guid.NewGuid()));
        var decision = allowed ? AccessDecision.Allow("test", "server-result-323") : Denied();

        // Act
        await setup.Writer.WriteAsync(Request() with { Action = action }, decision);

        // Assert
        setup.Audit.VerifyNoOtherCalls();
        setup.Context.VerifyNoOtherCalls();
        Assert.That(setup.Alarms, Is.Empty);
    }

    [TestCase(true, RevisionActions.Approve, AuditRejectionCode.OutcomeNotAllowed)]
    [TestCase(false, "laboratory.read", AuditRejectionCode.UnknownEventType)]
    public async Task WriteResult_NonApplicableDecision_ReturnsExplicitRejection(bool allowed, string action, AuditRejectionCode reason)
    {
        // Arrange
        var setup = new Harness(AuditWriteResult.Recorded(Guid.NewGuid()));
        var decision = allowed ? AccessDecision.Allow("test", "server-result-323") : Denied();

        // Act
        var result = await setup.Writer.WriteResultAsync(Request() with { Action = action }, decision);

        // Assert
        Assert.That(result, Is.EqualTo(AuditWriteResult.Rejected(reason)));
        setup.Audit.VerifyNoOtherCalls();
        setup.Context.VerifyNoOtherCalls();
    }

    [Test]
    public async Task WriteOperation_CallerCanceled_ReturnsCanceledWithoutWriting()
    {
        // Arrange
        var setup = new Harness(AuditWriteResult.Recorded(Guid.NewGuid()));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        // Act
        var result = await setup.Writer.WriteOperationAsync(Request(), Denied(), cancellation.Token);

        // Assert
        Assert.That(result, Is.TypeOf<PersistenceResult<AuditWriteResult>.Canceled>());
        setup.Audit.VerifyNoOtherCalls();
        setup.Context.VerifyNoOtherCalls();
    }

    [Test]
    public async Task WriteResult_CallerCanceledDuringWrite_PreservesCanceledCompletion()
    {
        // Arrange
        var setup = new Harness(AuditWriteResult.Recorded(Guid.NewGuid()));
        using var cancellation = new CancellationTokenSource();
        setup.Audit.Setup(x => x.WriteAsync(It.IsAny<AuditEventDraft>(), It.IsAny<AuditContext>(), cancellation.Token))
            .Callback(() => cancellation.Cancel())
            .Returns(() => new ValueTask<AuditWriteResult>(Task.FromCanceled<AuditWriteResult>(cancellation.Token)));

        // Act
        var pending = setup.Writer.WriteResultAsync(Request(), Denied(), cancellation.Token).AsTask();
        await ((Task)pending).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

        // Assert
        Assert.That(pending.IsCanceled, Is.True);
        Assert.That(setup.Alarms, Is.Empty);
    }

    [Test]
    public async Task WriteResult_ProviderFaults_LogsOnlyStableDiagnosticAndCorrelation()
    {
        // Arrange
        var setup = new Harness(AuditWriteResult.Recorded(Guid.NewGuid()));
        setup.Audit.Setup(x => x.WriteAsync(It.IsAny<AuditEventDraft>(), It.IsAny<AuditContext>(), It.IsAny<CancellationToken>()))
            .Returns(() => new ValueTask<AuditWriteResult>(FaultedWriteAsync()));

        // Act
        var result = await setup.Writer.WriteResultAsync(Request(), Denied());

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(result.Status, Is.EqualTo(AuditWriteStatus.Unavailable));
            Assert.That(setup.Diagnostics, Has.Count.EqualTo(1));
            Assert.That(setup.Diagnostics[0].Text, Does.Contain("audit provider failed")
                .And.Contain("server-result-323").And.Not.Contain("provider-sensitive-content"));
            Assert.That(setup.Diagnostics[0].HasDiagnostic, Is.False);
            Assert.That(setup.Alarms, Is.Empty);
        });
    }

    [Test]
    public async Task WriteResult_ProviderCancellationWithoutCallerCancellation_ReturnsUnavailable()
    {
        // Arrange
        var setup = new Harness(AuditWriteResult.Recorded(Guid.NewGuid()));
        setup.Audit.Setup(x => x.WriteAsync(It.IsAny<AuditEventDraft>(), It.IsAny<AuditContext>(), It.IsAny<CancellationToken>()))
            .Returns(() => new ValueTask<AuditWriteResult>(Task.FromCanceled<AuditWriteResult>(new CancellationToken(true))));

        // Act
        var result = await setup.Writer.WriteResultAsync(Request(), Denied());

        // Assert
        Assert.That(result, Is.EqualTo(AuditWriteResult.Unavailable()));
    }

    [Test]
    public async Task WriteResult_ProviderFailsBeforeReturningTask_ReturnsUnavailable()
    {
        // Arrange
        var setup = new Harness(AuditWriteResult.Recorded(Guid.NewGuid()));
        setup.Context.Setup(x => x.GetContext()).Returns(() =>
        {
            _ = int.Parse("provider-sensitive-content");
            return new AuditMappingResult<AuditContext>.Failure(AuditRejectionCode.InvalidContext);
        });

        // Act
        var result = await setup.Writer.WriteResultAsync(Request(), Denied());

        // Assert
        Assert.That(result, Is.EqualTo(AuditWriteResult.Unavailable()));
        setup.Audit.VerifyNoOtherCalls();
    }

    private static async Task<AuditWriteResult> FaultedWriteAsync()
    {
        await Task.Yield();
        _ = int.Parse("provider-sensitive-content");
        return AuditWriteResult.Unavailable();
    }
}
