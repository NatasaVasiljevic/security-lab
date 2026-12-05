using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Platform.Api.Modules.Team21.Integration;
using Platform.Audit.Contracts;
using Team21.Acc.Core.Common;
using Team21.Acc.Core.Groups;
using Team21.Acc.Core.Groups.Interfaces;
using Team21.Acc.Core.Groups.Visibility;
using Team21.Acc.Core.Groups.Visibility.Interfaces;

namespace Platform.Tests.Team21;

public class Acc06DenialAuditTests
{
    private static readonly Guid CourseId = Guid.NewGuid();
    private static readonly MaterialRef Material = new(MaterialType.Assignment, Guid.NewGuid());

    [TestCase(GroupDenialAction.Create, "group.create", false)]
    [TestCase(GroupDenialAction.AddMember, "group.member.add", true)]
    [TestCase(GroupDenialAction.RemoveMember, "group.member.remove", true)]
    public async Task ConfirmedGroupDenial_RecordsOnlyApprovedFields(
        GroupDenialAction action, string actionId, bool hasVerifiedCourse)
    {
        var (writer, writes) = CreateWriter();
        var courseId = hasVerifiedCourse ? CourseId : (Guid?)null;
        var result = await new Acc06DenialAudit(writer.Object, NullLogger<Acc06DenialAudit>.Instance)
            .RecordConfirmedDenialAfterAccessAllowAsync(action, courseId);

        Assert.That(result.IsSuccess, Is.True);
        AssertDraft(writes, actionId, courseId, null);
    }

    [TestCase(DenialReason.NotCourseMember, "policy_denied")]
    [TestCase(DenialReason.NotInGroup, "policy_denied")]
    [TestCase(DenialReason.CourseArchived, "policy_denied")]
    [TestCase(DenialReason.AccountNotActive, "account_not_active")]
    [TestCase(DenialReason.NoRule, null)]
    public async Task ConfirmedMaterialReadDenial_MapsOnlyApprovedReasons(DenialReason reason, string? mapped)
    {
        var (writer, writes) = CreateWriter();
        var result = await new Acc06DenialAudit(writer.Object, NullLogger<Acc06DenialAudit>.Instance)
            .RecordConfirmedDenialAfterAccessAllowAsync(Material, reason, CourseId);

        Assert.That(result.IsSuccess, Is.True);
        AssertDraft(writes, "material.read", reason == DenialReason.NoRule ? null : CourseId, mapped);
    }

    [Test]
    public async Task InactiveAccountWithoutStoredRule_OmitsCourse()
    {
        var (writer, writes) = CreateWriter();
        var result = await new Acc06DenialAudit(writer.Object, NullLogger<Acc06DenialAudit>.Instance)
            .RecordConfirmedDenialAfterAccessAllowAsync(Material, DenialReason.AccountNotActive);

        Assert.That(result.IsSuccess, Is.True);
        AssertDraft(writes, "material.read", null, "account_not_active");
    }

    [TestCase(DenialReason.UnknownAction)]
    [TestCase(DenialReason.UnknownCourse)]
    [TestCase(DenialReason.UnknownVisibility)]
    [TestCase((DenialReason)99)]
    public async Task UnsupportedMaterialReason_DoesNotWrite(DenialReason reason)
    {
        var (writer, writes) = CreateWriter();
        var result = await new Acc06DenialAudit(writer.Object, NullLogger<Acc06DenialAudit>.Instance)
            .RecordConfirmedDenialAfterAccessAllowAsync(Material, reason, CourseId);

        Assert.That(result.Error?.Type, Is.EqualTo(ErrorType.Validation));
        Assert.That(writes, Is.Empty);
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task InvalidMaterialReference_IsNotConfirmedNoRule(bool invalidType)
    {
        var (writer, writes) = CreateWriter();
        var material = invalidType ? Material with { Type = (MaterialType)99 } : Material with { MaterialId = Guid.Empty };
        var result = await new Acc06DenialAudit(writer.Object, NullLogger<Acc06DenialAudit>.Instance)
            .RecordConfirmedDenialAfterAccessAllowAsync(material, DenialReason.NoRule);

        Assert.That(result.Error?.Type, Is.EqualTo(ErrorType.Validation));
        Assert.That(writes, Is.Empty);
    }

    [Test]
    public async Task UnsupportedGroupAction_DoesNotWrite()
    {
        var (writer, writes) = CreateWriter();
        var result = await new Acc06DenialAudit(writer.Object, NullLogger<Acc06DenialAudit>.Instance)
            .RecordConfirmedDenialAfterAccessAllowAsync((GroupDenialAction)0);

        Assert.That(result.Error?.Type, Is.EqualTo(ErrorType.Validation));
        Assert.That(writes, Is.Empty);
    }

    [TestCase(true, ErrorType.Internal)]
    [TestCase(false, ErrorType.Unavailable)]
    public async Task UnconfirmedWrite_ReturnsOnlyAnAuditFailureAndLogsSafeStatus(bool rejected, ErrorType error)
    {
        var response = rejected
            ? AuditWriteResult.Rejected(AuditRejectionCode.InvalidDetailValue)
            : AuditWriteResult.Unavailable();
        var (writer, writes) = CreateWriter(response);
        var logger = new RecordingLogger();
        var result = await new Acc06DenialAudit(writer.Object, logger)
            .RecordConfirmedDenialAfterAccessAllowAsync(GroupDenialAction.AddMember, CourseId);

        Assert.That(result.Error?.Type, Is.EqualTo(error));
        AssertDraft(writes, "group.member.add", CourseId, null);
        Assert.That(logger.Message, Does.Contain(response.Status.ToString()).And.Not.Contain(CourseId.ToString("D")));
    }

    [Test]
    public async Task WriterFault_IsReportedWithoutExceptionDetailsOrRetry()
    {
        var writer = new Mock<IAuditWriter>();
        writer.Setup(w => w.WriteAsync(It.IsAny<AuditEventDraft>(), It.IsAny<CancellationToken>()))
            .Returns(ValueTask.FromException<AuditWriteResult>(new InvalidOperationException("private writer details")));
        var logger = new RecordingLogger();
        var result = await new Acc06DenialAudit(writer.Object, logger)
            .RecordConfirmedDenialAfterAccessAllowAsync(GroupDenialAction.Create);

        Assert.That(result.Error?.Type, Is.EqualTo(ErrorType.Internal));
        Assert.That(logger.Message, Does.Contain(nameof(InvalidOperationException)).And.Not.Contain("private writer details"));
        writer.Verify(w => w.WriteAsync(It.IsAny<AuditEventDraft>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Test]
    public async Task LoggingFault_PreservesAuditFailureResult()
    {
        var (writer, _) = CreateWriter(AuditWriteResult.Unavailable());
        using var output = new StreamWriter(new MemoryStream());
        output.Dispose();
        var logger = new RecordingLogger(output);
        var result = await new Acc06DenialAudit(writer.Object, logger)
            .RecordConfirmedDenialAfterAccessAllowAsync(GroupDenialAction.Create);

        Assert.That(result.Error?.Type, Is.EqualTo(ErrorType.Unavailable));
        Assert.That(logger.Message, Does.Contain(nameof(AuditWriteStatus.Unavailable)));
    }

    [Test]
    public async Task IndependentDeadline_CancelsWriterAndReturnsAuditFailure()
    {
        var writer = new Mock<IAuditWriter>();
        writer.Setup(w => w.WriteAsync(It.IsAny<AuditEventDraft>(), It.IsAny<CancellationToken>()))
            .Returns(async (AuditEventDraft _, CancellationToken ct) =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                return AuditWriteResult.Unavailable();
            });
        var logger = new RecordingLogger();
        var result = await new Acc06DenialAudit(writer.Object, logger)
            .RecordConfirmedDenialAfterAccessAllowAsync(Material, DenialReason.NoRule)
            .AsTask().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.That(result.Error?.Type, Is.EqualTo(ErrorType.Unavailable));
        Assert.That(logger.Message, Does.Contain("DeadlineExceeded"));
        writer.Verify(w => w.WriteAsync(It.IsAny<AuditEventDraft>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestCase("Development")]
    [TestCase("Testing")]
    [TestCase("Production")]
    public async Task Host_RegistersBothContractsAsScoped(string environment)
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(environment);
            builder.UseSetting("ConnectionStrings:Membership", "");
            builder.UseSetting("ConnectionStrings:Identity", "");
            builder.UseSetting("ConnectionStrings:LabVisibility", "");
            builder.UseSetting("Team21:DemoSeed:Enabled", "false");
            builder.UseSetting("Team21:SeedTeacherDemo", "false");
            builder.ConfigureLogging(logging => logging.ClearProviders());
        });
        await using var first = factory.Services.CreateAsyncScope();
        await using var second = factory.Services.CreateAsyncScope();

        AssertScoped<IGroupDenialAudit>(first.ServiceProvider, second.ServiceProvider);
        AssertScoped<IMaterialReadDenialAudit>(first.ServiceProvider, second.ServiceProvider);
    }

    private static void AssertScoped<T>(IServiceProvider first, IServiceProvider second) where T : notnull
    {
        var service = first.GetRequiredService<T>();
        Assert.That(service, Is.TypeOf<Acc06DenialAudit>());
        Assert.That(first.GetServices<T>(), Is.EqualTo(new[] { service }));
        Assert.That(first.GetRequiredService<T>(), Is.SameAs(service));
        Assert.That(second.GetRequiredService<T>(), Is.Not.SameAs(service));
    }

    private static (Mock<IAuditWriter> Writer, List<AuditEventDraft> Writes) CreateWriter(AuditWriteResult? response = null)
    {
        var writes = new List<AuditEventDraft>();
        var writer = new Mock<IAuditWriter>();
        writer.Setup(w => w.WriteAsync(It.IsAny<AuditEventDraft>(), It.IsAny<CancellationToken>()))
            .Callback((AuditEventDraft draft, CancellationToken _) => writes.Add(draft))
            .ReturnsAsync(response ?? AuditWriteResult.Recorded(Guid.NewGuid()));
        return (writer, writes);
    }

    private static void AssertDraft(List<AuditEventDraft> writes, string action, Guid? courseId, string? reason)
    {
        Assert.That(writes, Has.Count.EqualTo(1));
        var draft = writes[0];
        var details = new Dictionary<string, string> { ["action"] = action };
        if (reason is not null)
            details["denialReason"] = reason;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(draft.EventType, Is.EqualTo(AuditEventTypes.AccessDenied));
            Assert.That(draft.Outcome, Is.EqualTo(AuditOutcome.Denied));
            Assert.That(draft.CourseId, Is.EqualTo(courseId));
            Assert.That(draft.Resource, Is.Null);
            Assert.That(draft.EventId, Is.Null);
            Assert.That(draft.Details, Is.EqualTo(details));
        }
    }

    private sealed class RecordingLogger(TextWriter? output = null) : ILogger<Acc06DenialAudit>
    {
        public string? Message { get; private set; }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Message = formatter(state, exception);
            output?.WriteLine(Message);
        }
    }
}
