// ASN-04 / ASN-06 TIM 15 (member 5: audit and API)
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Platform.Api.Modules.Assignments.Commands;
using Platform.Assignments.Contracts;
using Platform.Assignments.Domain.Models;
using Platform.Audit.Contracts;

namespace Platform.Tests.Assignments;

// AssignmentAuditWriter: actor, action, time, outcome and correlation ID come from the server context; refusals also
// go to the central Audit module as access.denied; no secrets, answers or free text are written (AUD-01, AUD-03, AUD-04).
[TestFixture]
public sealed class AssignmentAuditWriterTests
{
    private const string ActorId = "aaaaaaaa-0000-0000-0000-00000000000a";
    private const string StudentId = "bbbbbbbb-0000-0000-0000-00000000000b";
    private const string Correlation = "corr-asn-0001";
    private static readonly Guid AssignmentId = Guid.Parse("a0000000-0000-0000-0000-000000000001");
    private static readonly Guid CourseId = Guid.Parse("10000000-0000-0000-0000-000000000001");
    private static readonly DateTimeOffset Now = new(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);

    [Test]
    public async Task AttemptLimit_IsWrittenCentrallyAsAccessDenied_WithOnlyActionCourseAndPolicy()
    {
        var (writer, central, _) = Create();

        var stored = await writer.TryWriteAsync(Record(
            AssignmentCommandActions.AttemptStart, AuditOutcome.Denied, AssignmentAuditReasonCodes.AttemptLimit));

        var draft = central.Drafts.Single();
        Assert.Multiple(() =>
        {
            Assert.That(stored, Is.True);
            Assert.That(draft.EventType, Is.EqualTo(AuditEventTypes.AccessDenied));
            Assert.That(draft.Outcome, Is.EqualTo(AuditOutcome.Denied));
            Assert.That(draft.CourseId, Is.EqualTo(CourseId));
            Assert.That(draft.Details!["action"], Is.EqualTo("assignment.attempt.start"));
            Assert.That(draft.Details["denialReason"], Is.EqualTo("policy_denied"));
            Assert.That(draft.Details["policyId"], Is.EqualTo("asn04.attempt_limit"));
            Assert.That(draft.Details["policyVersion"], Is.EqualTo("v1"));
            Assert.That(draft.Details.Values, Has.None.Contains(StudentId), "no student ID in the central event");
            Assert.That(central.Tokens.Single(), Is.EqualTo(CancellationToken.None));
        });
    }

    [Test]
    public async Task DeadlineDenial_FromUseCasePort_IsAsn06Forbidden()
    {
        var (writer, central, _) = Create();
        IDeadlineExtensionAuditWriter port = writer;

        var stored = await port.TryWriteAsync(new DeadlineExtensionAuditEntry(
            DeadlineExtensionAuditOutcome.Denied, AssignmentId, CourseId.ToString("D"), StudentId,
            null, null, DeadlineExtensionReasonCodes.Forbidden));

        Assert.That(stored, Is.True);
        Assert.That(central.Drafts.Single().Details!["policyId"], Is.EqualTo("asn06.forbidden"));
        Assert.That(central.Drafts.Single().Details!["action"], Is.EqualTo("assignment.deadline.extend"));
    }

    [Test]
    public async Task SecurityLog_HasActorActionTimeOutcomeAndCorrelationId()
    {
        var (writer, _, logger) = Create();

        await writer.TryWriteAsync(Record(
            AssignmentCommandActions.DeadlineExtend, AuditOutcome.Failure, "invalid_deadline",
            previous: new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero),
            next: new DateTimeOffset(2029, 1, 1, 0, 0, 0, TimeSpan.Zero)));

        var entry = logger.Entries.Single();
        Assert.Multiple(() =>
        {
            Assert.That(entry.Level, Is.EqualTo(LogLevel.Warning));
            Assert.That(entry.Values["Actor"], Is.EqualTo(ActorId));
            Assert.That(entry.Values["Action"], Is.EqualTo("assignment.deadline.extend"));
            Assert.That(entry.Values["Time"], Is.EqualTo(Now.ToString("O")));
            Assert.That(entry.Values["Outcome"], Is.EqualTo("failure"));
            Assert.That(entry.Values["CorrelationId"], Is.EqualTo(Correlation));
            Assert.That(entry.Values["Reason"], Is.EqualTo("invalid_deadline"));
            Assert.That(entry.Values["PreviousDueAt"], Is.EqualTo("2030-01-01T00:00:00Z"));
            Assert.That(entry.Values["NewDueAt"], Is.EqualTo("2029-01-01T00:00:00Z"));
        });
    }

    // ASN-04: a started attempt goes to the catalog type assignment.attempt.started, with the attempt as resource.
    [Test]
    public async Task AttemptSuccess_IsWrittenAsAttemptStarted_WithAttemptResource()
    {
        var (writer, central, logger) = Create();
        var attemptId = Guid.Parse("cccccccc-0000-0000-0000-00000000000c");

        var stored = await writer.TryWriteAsync(
            Record(AssignmentCommandActions.AttemptStart, AuditOutcome.Success, null) with { AttemptId = attemptId });

        var draft = central.Drafts.Single();
        Assert.Multiple(() =>
        {
            Assert.That(stored, Is.True);
            Assert.That(draft.EventType, Is.EqualTo(AuditEventTypes.AssignmentAttemptStarted));
            Assert.That(draft.Outcome, Is.EqualTo(AuditOutcome.Success));
            Assert.That(draft.CourseId, Is.EqualTo(CourseId));
            Assert.That(draft.Resource, Is.EqualTo(new AuditResourceRef(AuditResourceTypes.Attempt, attemptId.ToString("D"))));
            Assert.That(draft.Details!.Keys, Is.EquivalentTo(new[] { "assignmentId" }));
            Assert.That(draft.Details["assignmentId"], Is.EqualTo(AssignmentId.ToString("D")));
            Assert.That(logger.Entries.Single().Level, Is.EqualTo(LogLevel.Information));
        });
    }

    [Test]
    public async Task AttemptFailure_IsWrittenAsAttemptStartedFailure_WithReason()
    {
        var (writer, central, _) = Create();

        var stored = await writer.TryWriteAsync(Record(
            AssignmentCommandActions.AttemptStart, AuditOutcome.Failure, AssignmentAuditReasonCodes.NotAvailable));

        var draft = central.Drafts.Single();
        Assert.That(stored, Is.True);
        Assert.That(draft.EventType, Is.EqualTo(AuditEventTypes.AssignmentAttemptStarted));
        Assert.That(draft.Outcome, Is.EqualTo(AuditOutcome.Failure));
        Assert.That(draft.Resource, Is.Null);
        Assert.That(draft.Details!["reasonCode"], Is.EqualTo("not_available"));
    }

    // ASN-06: a failed extension goes to assignment.deadline.extended; the student is the Account resource.
    [Test]
    public async Task DeadlineFailure_IsWrittenAsDeadlineExtendedFailure()
    {
        var (writer, central, _) = Create();
        IDeadlineExtensionAuditWriter port = writer;

        var stored = await port.TryWriteAsync(new DeadlineExtensionAuditEntry(
            DeadlineExtensionAuditOutcome.Failure, AssignmentId, CourseId.ToString("D"), StudentId,
            new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2029, 1, 1, 0, 0, 0, TimeSpan.Zero),
            DeadlineExtensionReasonCodes.InvalidDeadline));

        var draft = central.Drafts.Single();
        Assert.Multiple(() =>
        {
            Assert.That(stored, Is.True);
            Assert.That(draft.EventType, Is.EqualTo(AuditEventTypes.AssignmentDeadlineExtended));
            Assert.That(draft.Outcome, Is.EqualTo(AuditOutcome.Failure));
            Assert.That(draft.CourseId, Is.EqualTo(CourseId));
            Assert.That(draft.Resource, Is.EqualTo(new AuditResourceRef(AuditResourceTypes.Account, StudentId)));
            Assert.That(draft.Details!["reasonCode"], Is.EqualTo("invalid_deadline"));
            Assert.That(draft.Details["previousDueAt"], Is.EqualTo("2030-01-01T00:00:00.0000000Z"));
            Assert.That(draft.Details["newDueAt"], Is.EqualTo("2029-01-01T00:00:00.0000000Z"));
        });
    }

    // The successful extension is written by the store in the transaction of the new deadline (D3).
    [Test]
    public async Task DeadlineSuccess_IsOnlyLogged_TheStoreRecordsItTransactionally()
    {
        var (writer, central, logger) = Create();

        var stored = await writer.TryWriteAsync(Record(AssignmentCommandActions.DeadlineExtend, AuditOutcome.Success, null));

        Assert.That(stored, Is.True);
        Assert.That(central.Drafts, Is.Empty);
        Assert.That(logger.Entries.Single().Level, Is.EqualTo(LogLevel.Information));
    }

    // Team 12: the course is the platform course GUID; it is never invented.
    [TestCase(AssignmentCommandActions.AttemptStart, "not_available", "course-oib")]
    [TestCase(AssignmentCommandActions.DeadlineExtend, "not_enrolled", "course-oib")]
    [TestCase(AssignmentCommandActions.DeadlineExtend, "not_enrolled", null)]
    [TestCase(AssignmentCommandActions.AttemptStart, "attempt_limit", "10000000-0000-0000-0000-000000000001")]
    [TestCase(AssignmentCommandActions.DeadlineExtend, "forbidden", "10000000-0000-0000-0000-000000000001")]
    public async Task FailureThatTheCatalogWouldRefuse_IsNotSentCentrally_AndRaisesAlarm(
        string action, string reason, string? course)
    {
        var (writer, central, logger) = Create();

        var stored = await writer.TryWriteAsync(
            Record(action, AuditOutcome.Failure, reason) with { CourseId = course });

        Assert.That(stored, Is.False);
        Assert.That(central.Drafts, Is.Empty);
        Assert.That(logger.Entries.Any(e => e.Level == LogLevel.Error), Is.True);
    }

    [Test]
    public async Task DeniedWithoutPlatformCourse_IsStillAccessDenied_WithoutCourse()
    {
        var (writer, central, _) = Create();

        await writer.TryWriteAsync(
            Record(AssignmentCommandActions.AttemptStart, AuditOutcome.Denied, "forbidden") with { CourseId = "course-oib" });

        Assert.That(central.Drafts.Single().EventType, Is.EqualTo(AuditEventTypes.AccessDenied));
        Assert.That(central.Drafts.Single().CourseId, Is.Null);
    }

    // For member 1: the Success draft and trusted context for ITransactionalAuditWriter in SaveAsync.
    [Test]
    public void StoreDraft_ForSuccessfulExtension_HasCourseStudentAndDeadlines()
    {
        var value = new StudentDeadlineOverride(
            AssignmentId, StudentId,
            new DateTimeOffset(2030, 2, 1, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero),
            ActorId, Now);

        var draft = AssignmentAuditDrafts.DeadlineExtended(value, CourseId.ToString("D"))!;
        var context = AssignmentAuditDrafts.ContextFor(value, Correlation)!;

        Assert.Multiple(() =>
        {
            Assert.That(draft.EventType, Is.EqualTo(AuditEventTypes.AssignmentDeadlineExtended));
            Assert.That(draft.Outcome, Is.EqualTo(AuditOutcome.Success));
            Assert.That(draft.CourseId, Is.EqualTo(CourseId));
            Assert.That(draft.Resource, Is.EqualTo(new AuditResourceRef(AuditResourceTypes.Account, StudentId)));
            Assert.That(draft.Details!.Keys, Is.EquivalentTo(new[] { "assignmentId", "previousDueAt", "newDueAt" }));
            Assert.That(context.Actor, Is.EqualTo(AuditActor.ForUser(Guid.Parse(ActorId))));
            Assert.That(context.CorrelationId, Is.EqualTo(Correlation));
        });
    }

    [TestCase("course-oib", StudentId)]
    [TestCase("10000000-0000-0000-0000-000000000001", "student-2021-0136")]
    public void StoreDraft_WithoutPlatformCourseOrAccountStudent_IsNull(string course, string student)
    {
        var value = new StudentDeadlineOverride(
            AssignmentId, student,
            new DateTimeOffset(2030, 2, 1, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero),
            ActorId, Now);

        Assert.That(AssignmentAuditDrafts.DeadlineExtended(value, course), Is.Null);
    }

    [Test]
    public async Task WithoutActorAndCorrelation_RecordsAnonymousAndNone_NeverAValueFromTheRecord()
    {
        var (writer, _, logger) = Create(actorId: null, correlationId: null);

        await writer.TryWriteAsync(Record(AssignmentCommandActions.AttemptStart, AuditOutcome.Denied, "forbidden"));

        Assert.That(logger.Entries[0].Values["Actor"], Is.EqualTo(AssignmentAuditWriter.Anonymous));
        Assert.That(logger.Entries[0].Values["CorrelationId"], Is.EqualTo(AssignmentAuditWriter.NoCorrelation));
    }

    [TestCase("Bad Reason!")]
    [TestCase("token=eyJhbGciOi")]
    [TestCase("UPPER")]
    public async Task ReasonOutsideCodeFormat_IsNeverWritten(string reason)
    {
        var (writer, central, logger) = Create();

        await writer.TryWriteAsync(Record(AssignmentCommandActions.DeadlineExtend, AuditOutcome.Denied, reason));

        Assert.That(logger.Entries[0].Values["Reason"], Is.EqualTo("-"));
        Assert.That(central.Drafts.Single().Details!["policyId"], Is.EqualTo("asn06.forbidden"));
        Assert.That(logger.Entries.SelectMany(e => e.Values.Values).OfType<string>(), Has.None.Contains(reason));
    }

    [Test]
    public async Task CentralUnavailable_ReturnsFalse_AndRaisesAlarm()
    {
        var (writer, central, logger) = Create(result: AuditWriteResult.Unavailable());

        var stored = await writer.TryWriteAsync(Record(AssignmentCommandActions.AttemptStart, AuditOutcome.Denied, "forbidden"));

        Assert.That(stored, Is.False);
        Assert.That(central.Drafts, Has.Count.EqualTo(1));
        Assert.That(logger.Entries.Any(e => e.Level == LogLevel.Error), Is.True);
    }

    [Test]
    public void CentralThrows_DoesNotThrow_AndReturnsFalse()
    {
        var (writer, central, _) = Create();
        central.Throw = true;

        bool stored = true;
        Assert.DoesNotThrowAsync(async () =>
            stored = await writer.TryWriteAsync(Record(AssignmentCommandActions.AttemptStart, AuditOutcome.Denied, "forbidden")));
        Assert.That(stored, Is.False);
    }

    [Test]
    public void DeadlineEntry_MapsOutcomeAndKeepsDeadlines()
    {
        var previous = new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var next = new DateTimeOffset(2030, 2, 1, 0, 0, 0, TimeSpan.Zero);

        var record = AssignmentAuditWriter.FromDeadlineEntry(new DeadlineExtensionAuditEntry(
            DeadlineExtensionAuditOutcome.Failure, AssignmentId, "course", StudentId, previous, next, "save_failed"));

        Assert.Multiple(() =>
        {
            Assert.That(record.Action, Is.EqualTo(AssignmentCommandActions.DeadlineExtend));
            Assert.That(record.Outcome, Is.EqualTo(AuditOutcome.Failure));
            Assert.That(record.PreviousDueAtUtc, Is.EqualTo(previous));
            Assert.That(record.NewDueAtUtc, Is.EqualTo(next));
            Assert.That(record.ReasonCode, Is.EqualTo("save_failed"));
        });
    }

    [Test]
    public void CentralDraft_WithNonGuidCourse_HasNoCourse()
    {
        var draft = AssignmentAuditWriter.ToCentralDraft(new AssignmentAuditRecord(
            AssignmentCommandActions.DeadlineExtend, AuditOutcome.Denied, AssignmentId, CourseId: "course-oib"));

        Assert.That(draft.CourseId, Is.Null);
    }

    [Test]
    public void RequestActor_AcceptsOneGuidOnly()
    {
        var actor = new AssignmentRequestActor();

        Assert.That(actor.TrySet("not-a-guid"), Is.False);
        Assert.That(actor.TrySet(Guid.Empty.ToString()), Is.False);
        Assert.That(actor.TrySet(ActorId.ToUpperInvariant()), Is.True);
        Assert.That(actor.TrySet(StudentId), Is.False, "the actor of a request cannot be replaced");
        Assert.That(actor.ActorId, Is.EqualTo(ActorId));
    }

    // The drafts follow the real Audit catalog (Team 12): the real writer answers Unavailable without a database,
    // never Rejected, when the event matches the contract.
    [TestCase("assignment.attempt.start", "forbidden")]
    [TestCase("assignment.attempt.start", "attempt_limit")]
    [TestCase("assignment.deadline.extend", "forbidden")]
    public async Task CentralDraft_IsAcceptedByRealAuditCatalog(string action, string reason)
    {
        using var factory = new HostFactory();
        await using var scope = factory.Services.CreateAsyncScope();
        var trusted = scope.ServiceProvider.GetRequiredService<ITrustedAuditWriter>();
        var draft = AssignmentAuditWriter.ToCentralDraft(
            new AssignmentAuditRecord(action, AuditOutcome.Denied, AssignmentId, CourseId.ToString("D"), StudentId, reason));

        var result = await trusted.WriteAsync(draft, new AuditContext(AuditActor.ForUser(Guid.NewGuid()), "asn-test"));

        Assert.That(result.Status, Is.Not.EqualTo(AuditWriteStatus.Rejected), result.RejectionCode.ToString());
    }

    // The assignment drafts follow the real catalog as well (Team 12 review): Success and Failure of both types.
    [TestCase("success")]
    [TestCase("attempt_failure")]
    [TestCase("deadline_failure")]
    [TestCase("deadline_failure_without_student")]
    [TestCase("store_success")]
    public async Task AssignmentDraft_IsAcceptedByRealAuditCatalog(string kind)
    {
        var draft = kind switch
        {
            "success" => AssignmentAuditDrafts.AttemptStarted(
                AuditOutcome.Success, AssignmentId, CourseId.ToString("D"), Guid.NewGuid(), null),
            "attempt_failure" => AssignmentAuditDrafts.AttemptStarted(
                AuditOutcome.Failure, AssignmentId, CourseId.ToString("D"), null, "storage_unavailable"),
            "deadline_failure" => AssignmentAuditDrafts.DeadlineExtended(
                AuditOutcome.Failure, AssignmentId, CourseId.ToString("D"), StudentId,
                new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero), Now, "invalid_deadline"),
            "deadline_failure_without_student" => AssignmentAuditDrafts.DeadlineExtended(
                AuditOutcome.Failure, AssignmentId, CourseId.ToString("D"), null, null, null, "invalid_student"),
            _ => AssignmentAuditDrafts.DeadlineExtended(
                new StudentDeadlineOverride(
                    AssignmentId, StudentId,
                    new DateTimeOffset(2030, 2, 1, 0, 0, 0, TimeSpan.Zero),
                    new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero),
                    ActorId, Now),
                CourseId.ToString("D")),
        };

        using var factory = new HostFactory();
        await using var scope = factory.Services.CreateAsyncScope();
        var trusted = scope.ServiceProvider.GetRequiredService<ITrustedAuditWriter>();

        var result = await trusted.WriteAsync(draft!, new AuditContext(AuditActor.ForUser(Guid.NewGuid()), "asn-test"));

        Assert.That(result.Status, Is.Not.EqualTo(AuditWriteStatus.Rejected), result.RejectionCode.ToString());
    }

    [Test]
    public async Task RealHost_ResolvesOneAdapterForBothPorts()
    {
        using var factory = new HostFactory();
        await using var scope = factory.Services.CreateAsyncScope();

        var forUseCase = scope.ServiceProvider.GetRequiredService<IDeadlineExtensionAuditWriter>();
        var forApi = scope.ServiceProvider.GetRequiredService<IAssignmentAuditWriter>();

        Assert.That(forUseCase, Is.TypeOf<AssignmentAuditWriter>());
        Assert.That(forUseCase, Is.SameAs(forApi));
    }

    private static AssignmentAuditRecord Record(
        string action,
        AuditOutcome outcome,
        string? reason,
        DateTimeOffset? previous = null,
        DateTimeOffset? next = null) =>
        new(action, outcome, AssignmentId, CourseId.ToString("D"), StudentId, reason, previous, next);

    private static (AssignmentAuditWriter Writer, RecordingAuditWriter Central, CapturingLogger Logger) Create(
        string? actorId = ActorId,
        string? correlationId = Correlation,
        AuditWriteResult? result = null)
    {
        var actor = new AssignmentRequestActor();
        if (actorId is not null)
        {
            actor.TrySet(actorId);
        }

        var central = new RecordingAuditWriter(result ?? AuditWriteResult.Recorded(Guid.NewGuid()));
        var logger = new CapturingLogger();
        var writer = new AssignmentAuditWriter(
            central, new FixedCorrelation(correlationId), actor, new FixedTime(Now), logger);
        return (writer, central, logger);
    }

    private sealed class FixedCorrelation(string? id) : ICorrelationContext
    {
        public string? CorrelationId { get; } = id;
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class RecordingAuditWriter(AuditWriteResult result) : IAuditWriter
    {
        public List<AuditEventDraft> Drafts { get; } = new();
        public List<CancellationToken> Tokens { get; } = new();
        public bool Throw { get; set; }

        public ValueTask<AuditWriteResult> WriteAsync(AuditEventDraft draft, CancellationToken cancellationToken = default)
        {
            if (Throw)
            {
                throw new InvalidOperationException("audit failure");
            }

            Drafts.Add(draft);
            Tokens.Add(cancellationToken);
            return ValueTask.FromResult(result);
        }
    }

    private sealed class CapturingLogger : ILogger<AssignmentAuditWriter>
    {
        public List<(LogLevel Level, Dictionary<string, object?> Values)> Entries { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            var values = new Dictionary<string, object?>(StringComparer.Ordinal);
            if (state is IEnumerable<KeyValuePair<string, object?>> pairs)
            {
                foreach (var pair in pairs)
                {
                    values[pair.Key] = pair.Value;
                }
            }

            Entries.Add((logLevel, values));
        }
    }

    private sealed class HostFactory : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.ConfigureLogging(logging => logging.ClearProviders());
        }
    }
}
