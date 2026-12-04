using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Platform.Api.Modules.Laboratories.Application;
using Platform.Api.Modules.Laboratories.Infrastructure;
using Platform.Audit.Contracts;

namespace Laboratories.Tests;

// LAB-03 (KT2): odbijanja kao access.denied u centralnom auditu (AUD-01).
[TestFixture]
public sealed class AuditLabAccessAuditTests
{
    private static readonly Guid CourseId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");

    [Test]
    public void ToDraft_ContainsOnlyActionCourseAndReasonCode()
    {
        AuditEventDraft draft = AuditLabAccessAudit.ToDraft(LabActions.Read, CourseId, LabOpenCodes.NotCourseMember);

        Assert.Multiple(() =>
        {
            Assert.That(draft.EventType, Is.EqualTo(AuditEventTypes.AccessDenied));
            Assert.That(draft.Outcome, Is.EqualTo(AuditOutcome.Denied));
            Assert.That(draft.CourseId, Is.EqualTo(CourseId));
            Assert.That(draft.Resource, Is.Null);
            Assert.That(draft.Details, Is.EquivalentTo(new Dictionary<string, string>
            {
                ["action"] = "laboratory.read",
                ["denialReason"] = "policy_denied",
                ["policyId"] = "lab03.not_course_member",
                ["policyVersion"] = "v1",
            }));
        });
    }

    [Test]
    public void ToDraft_WithoutCourse_LeavesCourseEmpty()
    {
        AuditEventDraft draft = AuditLabAccessAudit.ToDraft(LabActions.Rename, Guid.Empty, LabRenameCodes.NoCourse);

        Assert.That(draft.CourseId, Is.Null);
        Assert.That(draft.Details!["policyId"], Is.EqualTo("lab03.no_course"));
    }

    [TestCase("NotCourseMember", "not_course_member")]
    [TestCase("StudentDraft", "student_draft")]
    [TestCase("NotOwner", "not_owner")]
    [TestCase("NotCourseTeacher", "not_course_teacher")]
    [TestCase("NoCourse", "no_course")]
    public void ToAuditCode_ConvertsReasonCodeToAuditFormat(string reasonCode, string expected)
    {
        Assert.That(AuditLabAccessAudit.ToAuditCode(reasonCode), Is.EqualTo(expected));
    }

    [Test]
    public async Task RecordDenied_WritesOneDraftWithoutCancellation_AndNoAlarmWhenRecorded()
    {
        var writer = new RecordingAuditWriter(AuditWriteResult.Recorded(Guid.NewGuid()));
        var logger = new CountingLogger();
        var audit = new AuditLabAccessAudit(writer, logger);

        await audit.RecordDeniedAsync(LabActions.Rename, CourseId, LabRenameCodes.NotOwner);

        Assert.Multiple(() =>
        {
            Assert.That(writer.Drafts, Has.Count.EqualTo(1));
            Assert.That(writer.Drafts[0].Details!["policyId"], Is.EqualTo("lab03.not_owner"));
            // Po ugovoru Audit-a: odluka je vec doneta, upis se ne otkazuje.
            Assert.That(writer.Tokens[0].CanBeCanceled, Is.False);
            Assert.That(logger.Warnings, Is.EqualTo(0));
        });
    }

    [Test]
    public async Task RecordDenied_WhenAuditRejects_LogsAlarm()
    {
        var writer = new RecordingAuditWriter(AuditWriteResult.Rejected(AuditRejectionCode.InvalidContext));
        var logger = new CountingLogger();
        var audit = new AuditLabAccessAudit(writer, logger);

        await audit.RecordDeniedAsync(LabActions.Read, CourseId, LabOpenCodes.NotOwner);

        Assert.That(writer.Drafts, Has.Count.EqualTo(1));
        Assert.That(logger.Warnings, Is.EqualTo(1));
    }

    [Test]
    public async Task RecordDenied_WhenAuditIsUnavailable_LogsAlarm()
    {
        var writer = new RecordingAuditWriter(AuditWriteResult.Unavailable());
        var logger = new CountingLogger();
        var audit = new AuditLabAccessAudit(writer, logger);

        await audit.RecordDeniedAsync(LabActions.Read, CourseId, LabOpenCodes.NotOwner);

        Assert.That(writer.Drafts, Has.Count.EqualTo(1));
        Assert.That(logger.Warnings, Is.EqualTo(1));
    }

    [TestCase("laboratory.create", "NotCourseTeacher")]
    [TestCase("laboratory.read", "NotCourseMember")]
    [TestCase("laboratory.read", "StudentDraft")]
    [TestCase("laboratory.rename", "NotOwner")]
    public async Task Draft_IsAcceptedByRealAuditCatalog(string action, string reasonCode)
    {
        // Pravi AuditWriter proverava katalog PRE skladista: bez baze je ishod Unavailable,
        // a nikad Rejected ako je dogadjaj po ugovoru ispravan.
        using var factory = new HostFactory();
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        var writer = scope.ServiceProvider.GetRequiredService<ITrustedAuditWriter>();
        AuditEventDraft draft = AuditLabAccessAudit.ToDraft(action, CourseId, reasonCode);

        AuditWriteResult anonymous = await writer.WriteAsync(draft, new AuditContext(AuditActor.Anonymous, "lab03-test"));
        AuditWriteResult user = await writer.WriteAsync(draft, new AuditContext(AuditActor.ForUser(Guid.NewGuid()), "lab03-test"));

        Assert.That(anonymous.Status, Is.Not.EqualTo(AuditWriteStatus.Rejected), anonymous.RejectionCode.ToString());
        Assert.That(user.Status, Is.Not.EqualTo(AuditWriteStatus.Rejected), user.RejectionCode.ToString());
    }

    private sealed class RecordingAuditWriter(AuditWriteResult result) : IAuditWriter
    {
        public List<AuditEventDraft> Drafts { get; } = new();
        public List<CancellationToken> Tokens { get; } = new();

        public ValueTask<AuditWriteResult> WriteAsync(AuditEventDraft draft, CancellationToken cancellationToken = default)
        {
            Drafts.Add(draft);
            Tokens.Add(cancellationToken);
            return ValueTask.FromResult(result);
        }
    }

    // Broji upozorenja (tehnicki alarm) koja adapter upise.
    private sealed class CountingLogger : ILogger<AuditLabAccessAudit>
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
