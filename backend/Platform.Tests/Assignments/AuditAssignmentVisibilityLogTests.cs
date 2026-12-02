// ASN-05 TIM 13
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Platform.Api.Modules.Assignments;
using Platform.Assignments.Contracts;
using Platform.Assignments.Domain.Enums;
using Platform.Assignments.Domain.Models;
using Platform.Assignments.Infrastructure;
using Platform.Audit.Contracts;

namespace Platform.Tests.Assignments;

// ASN-05: a hidden assignment is also written to the central audit as access.denied (AUD-01, AUD-21).
[TestFixture]
public sealed class AuditAssignmentVisibilityLogTests
{
    private static readonly Guid CourseId = Guid.Parse("10000000-0000-0000-0000-000000000001");
    private static readonly Guid AssignmentId = Guid.Parse("a0000000-0000-0000-0000-000000000002");
    private const string StudentId = "bbbbbbbb-0000-0000-0000-00000000000b";

    [Test]
    public async Task RecordHidden_WritesAccessDeniedWithOnlyActionCourseAndReason()
    {
        var (log, writer, inner) = await CreateAsync(AuditWriteResult.Recorded(Guid.NewGuid()));

        await log.RecordHiddenAsync(StudentId, AssignmentId, "NotGroupMember");

        var draft = writer.Drafts.Single();
        Assert.Multiple(() =>
        {
            Assert.That(draft.EventType, Is.EqualTo(AuditEventTypes.AccessDenied));
            Assert.That(draft.Outcome, Is.EqualTo(AuditOutcome.Denied));
            Assert.That(draft.CourseId, Is.EqualTo(CourseId));
            Assert.That(draft.Details!["action"], Is.EqualTo("assignment.list.visible"));
            Assert.That(draft.Details["denialReason"], Is.EqualTo("policy_denied"));
            Assert.That(draft.Details["policyId"], Is.EqualTo("asn05.not_group_member"));
            Assert.That(draft.Details.Values, Has.None.Contains("group-a"));
            Assert.That(draft.Details.Values, Has.None.Contains(StudentId));
            Assert.That(inner.Count, Is.EqualTo(1), "the server log still gets the record");
            Assert.That(writer.Tokens.Single(), Is.EqualTo(CancellationToken.None));
        });
    }

    [Test]
    public async Task RecordHidden_CheckFailed_IsAuditedAsPolicyError()
    {
        var (log, writer, _) = await CreateAsync(AuditWriteResult.Recorded(Guid.NewGuid()));

        await log.RecordHiddenAsync(StudentId, AssignmentId, "CheckFailed");

        Assert.That(writer.Drafts.Single().Details!["denialReason"], Is.EqualTo("policy_error"));
    }

    [Test]
    public async Task RecordHidden_UnknownAssignment_IsAuditedWithoutCourse()
    {
        var (log, writer, _) = await CreateAsync(AuditWriteResult.Recorded(Guid.NewGuid()));

        await log.RecordHiddenAsync(StudentId, Guid.NewGuid(), "NotEnrolled");

        Assert.That(writer.Drafts.Single().CourseId, Is.Null);
    }

    [Test]
    public async Task RecordHidden_WhenAuditIsUnavailable_DoesNotThrowAndWarns()
    {
        var (log, _, _, logger) = await CreateWithLoggerAsync(AuditWriteResult.Unavailable());

        Assert.DoesNotThrowAsync(async () => await log.RecordHiddenAsync(StudentId, AssignmentId, "NotGroupMember"));
        Assert.That(logger.Warnings, Is.EqualTo(1));
    }

    [Test]
    public async Task RecordHidden_WhenAuditThrows_DoesNotThrow()
    {
        var (log, writer, _) = await CreateAsync(AuditWriteResult.Unavailable());
        writer.Throw = true;

        Assert.DoesNotThrowAsync(async () => await log.RecordHiddenAsync(StudentId, AssignmentId, "NotGroupMember"));
    }

    [Test]
    public async Task RecordHidden_WhenCancelled_IsPassedOn()
    {
        var (log, _, _) = await CreateAsync(AuditWriteResult.Recorded(Guid.NewGuid()));
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.ThrowsAsync<OperationCanceledException>(
            async () => await log.RecordHiddenAsync(StudentId, AssignmentId, "NotGroupMember", cts.Token));
    }

    [TestCase("NotGroupMember")]
    [TestCase("NotEnrolled")]
    [TestCase("UnsupportedScope")]
    [TestCase("CheckFailed")]
    public async Task Draft_IsAcceptedByRealAuditCatalog(string reasonCode)
    {
        // The real AuditWriter validates the catalog before storage: without a database the result is
        // Unavailable, never Rejected, when the event follows the contract.
        using var factory = new HostFactory();
        await using var scope = factory.Services.CreateAsyncScope();
        var writer = scope.ServiceProvider.GetRequiredService<ITrustedAuditWriter>();
        var draft = AuditAssignmentVisibilityLog.ToDraft(CourseId, reasonCode);

        var user = await writer.WriteAsync(draft, new AuditContext(AuditActor.ForUser(Guid.NewGuid()), "asn05-test"));

        Assert.That(user.Status, Is.Not.EqualTo(AuditWriteStatus.Rejected), user.RejectionCode.ToString());
    }

    [Test]
    public async Task RealHost_ResolvesAuditAdapterForVisibilityLog()
    {
        using var factory = new HostFactory();
        await using var scope = factory.Services.CreateAsyncScope();

        var log = scope.ServiceProvider.GetRequiredService<IAssignmentVisibilityLog>();

        Assert.That(log, Is.TypeOf<AuditAssignmentVisibilityLog>());
    }

    [TestCase("NotGroupMember", "not_group_member")]
    [TestCase("CheckFailed", "check_failed")]
    public void ToAuditCode_ConvertsReasonCode(string reasonCode, string expected) =>
        Assert.That(AuditAssignmentVisibilityLog.ToAuditCode(reasonCode), Is.EqualTo(expected));

    private static async Task<(AuditAssignmentVisibilityLog, RecordingAuditWriter, CountingInner)> CreateAsync(
        AuditWriteResult result)
    {
        var (log, writer, inner, _) = await CreateWithLoggerAsync(result);
        return (log, writer, inner);
    }

    private static async Task<(AuditAssignmentVisibilityLog, RecordingAuditWriter, CountingInner, CountingLogger)>
        CreateWithLoggerAsync(AuditWriteResult result)
    {
        var repository = new InMemoryAssignmentRepository();
        await repository.AddAsync(new Assignment(
            AssignmentId, CourseId.ToString("D"), "rev-1", null,
            new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero), 3, AssignmentScope.Group, groupId: "group-a"));

        var writer = new RecordingAuditWriter(result);
        var inner = new CountingInner();
        var logger = new CountingLogger();
        return (new AuditAssignmentVisibilityLog(inner, repository, writer, logger), writer, inner, logger);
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

    private sealed class CountingInner : IAssignmentVisibilityLog
    {
        public int Count { get; private set; }

        public ValueTask RecordHiddenAsync(string studentId, Guid assignmentId, string reasonCode,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Count++;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class CountingLogger : ILogger<AuditAssignmentVisibilityLog>
    {
        public int Warnings { get; private set; }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning)
            {
                Warnings++;
            }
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
