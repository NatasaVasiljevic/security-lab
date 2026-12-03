using System.Data.Common;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using Npgsql;
using Platform.Api.Modules.Team21.Integration;
using Platform.Audit.Application;
using Platform.Audit.Composition;
using Platform.Audit.Contracts;
using Team21.Acc.Core.Common;
using Team21.Acc.Core.Groups;
using Team21.Acc.Core.Groups.Interfaces;
using Team21.Acc.Infrastructure.Common;
using Team21.Acc.Infrastructure.Groups.Data;

namespace Platform.Tests.Team21;

public class TransactionalGroupAuditTests
{
    private static readonly Guid ActorId = Guid.NewGuid();
    private static readonly Guid CourseId = Guid.NewGuid();
    private static readonly Guid GroupId = Guid.NewGuid();
    private static readonly Guid MemberId = Guid.NewGuid();
    private static readonly AuditContext Context = new(AuditActor.ForUser(ActorId), "group-audit-test");

    [TestCase(AuditEventTypes.CourseGroupCreated)]
    [TestCase(AuditEventTypes.CourseGroupMemberAdded)]
    [TestCase(AuditEventTypes.CourseGroupMemberRemoved)]
    public async Task SuccessfulMapping_ForwardsContextAndExactCallerTransaction(string eventType)
    {
        var writer = new Mock<ITransactionalAuditWriter>();
        var transaction = new Mock<DbTransaction>();
        using var cancellation = new CancellationTokenSource();
        var ct = cancellation.Token;
        AuditEventDraft? draft = null;
        writer.Setup(w => w.WriteAsync(It.IsAny<AuditEventDraft>(), Context, transaction.Object, ct))
            .Callback((AuditEventDraft value, AuditContext _, DbTransaction _, CancellationToken _) => draft = value)
            .ReturnsAsync(AuditWriteResult.Recorded(Guid.NewGuid()));
        var audit = CreateAdapter(writer);

        var result = eventType switch
        {
            AuditEventTypes.CourseGroupCreated =>
                await audit.RecordGroupCreatedAsync(ActorId, CourseId, GroupId, transaction.Object, ct),
            AuditEventTypes.CourseGroupMemberAdded =>
                await audit.RecordMemberAddedAsync(ActorId, CourseId, GroupId, MemberId, transaction.Object, ct),
            _ => await audit.RecordMemberRemovedAsync(ActorId, CourseId, GroupId, MemberId, transaction.Object, ct)
        };

        var isCreation = eventType == AuditEventTypes.CourseGroupCreated;
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(draft, Is.Not.Null);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(draft!.EventType, Is.EqualTo(eventType));
            Assert.That(draft.Outcome, Is.EqualTo(AuditOutcome.Success));
            Assert.That(draft.CourseId, Is.EqualTo(CourseId));
            Assert.That(draft.Resource, Is.EqualTo(isCreation
                ? new AuditResourceRef(AuditResourceTypes.Group, GroupId.ToString("D"))
                : new AuditResourceRef(AuditResourceTypes.Account, MemberId.ToString("D"))));
            Assert.That(draft.Details, Is.EqualTo(isCreation
                ? null : new Dictionary<string, string> { ["groupId"] = GroupId.ToString("D") }));
            Assert.That(draft.EventId, Is.Null);
        }
        writer.Verify(w => w.WriteAsync(It.IsAny<AuditEventDraft>(), Context, transaction.Object, ct), Times.Once);
        transaction.VerifyNoOtherCalls();
    }

    [TestCase("actor")]
    [TestCase("course")]
    [TestCase("group")]
    [TestCase("member")]
    [TestCase("mismatch")]
    [TestCase("anonymous")]
    [TestCase("context")]
    public async Task InvalidIdentifiersOrContext_DoNotCallWriter(string invalid)
    {
        var writer = new Mock<ITransactionalAuditWriter>();
        var transaction = new Mock<DbTransaction>();
        var provider = new Mock<IAuditContextProvider>();
        provider.Setup(p => p.GetCurrentContext()).Returns(invalid switch
        {
            "context" => null,
            "mismatch" => Context with { Actor = AuditActor.ForUser(Guid.NewGuid()) },
            "anonymous" => Context with { Actor = AuditActor.Anonymous },
            _ => Context
        });
        var audit = new TransactionalGroupAudit(writer.Object, provider.Object, new CapturingLogger());

        var result = await audit.RecordMemberAddedAsync(
            invalid == "actor" ? Guid.Empty : ActorId, invalid == "course" ? Guid.Empty : CourseId,
            invalid == "group" ? Guid.Empty : GroupId, invalid == "member" ? Guid.Empty : MemberId, transaction.Object);

        Assert.That(result.Error?.Type, Is.EqualTo(ErrorType.Unavailable));
        writer.VerifyNoOtherCalls();
        transaction.VerifyNoOtherCalls();
    }

    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public async Task MandatoryWriteFailure_IsUnavailableAndRejectionDiagnosticIsSafe(bool rejected, bool loggerFails)
    {
        using var output = new StreamWriter(new MemoryStream());
        if (loggerFails)
            output.Dispose();
        var logger = new CapturingLogger(output);
        var writer = new Mock<ITransactionalAuditWriter>();
        var transaction = new Mock<DbTransaction>();
        writer.Setup(w => w.WriteAsync(It.IsAny<AuditEventDraft>(), Context, transaction.Object, default))
            .ReturnsAsync(rejected
                ? AuditWriteResult.Rejected(AuditRejectionCode.InvalidDetailValue)
                : AuditWriteResult.Unavailable());

        var result = await CreateAdapter(writer, logger)
            .RecordGroupCreatedAsync(ActorId, CourseId, GroupId, transaction.Object);

        Assert.That(result.Error, Is.EqualTo(Error.Unavailable("Group change could not be recorded.")));
        Assert.That(logger.Attempts, Is.EqualTo(rejected ? 1 : 0));
        if (rejected)
        {
            Assert.That(logger.Message, Does.Contain(nameof(AuditRejectionCode.InvalidDetailValue))
                .And.Contain(AuditEventTypes.CourseGroupCreated).And.Not.Contain(ActorId.ToString("D"))
                .And.Not.Contain(CourseId.ToString("D")).And.Not.Contain(GroupId.ToString("D"))
                .And.Not.Contain(Context.CorrelationId));
        }
        transaction.VerifyNoOtherCalls();
    }

    [Test]
    public void CanceledBeforeWrite_SkipsWriter()
    {
        var writer = new Mock<ITransactionalAuditWriter>();
        var transaction = new Mock<DbTransaction>();
        var ct = new CancellationToken(canceled: true);

        var result = CreateAdapter(writer).RecordGroupCreatedAsync(ActorId, CourseId, GroupId, transaction.Object, ct);

        Assert.That(result.IsCanceled, Is.True);
        writer.VerifyNoOtherCalls();
    }

    [Test]
    public void CanceledAfterRejection_RemainsObservableWhenLoggingFails()
    {
        using var cancellation = new CancellationTokenSource();
        using var output = new StreamWriter(new MemoryStream());
        output.Dispose();
        var logger = new CapturingLogger(output);
        var writer = new Mock<ITransactionalAuditWriter>();
        var transaction = new Mock<DbTransaction>();
        writer.Setup(w => w.WriteAsync(It.IsAny<AuditEventDraft>(), Context, transaction.Object, cancellation.Token))
            .Returns(() =>
            {
                cancellation.Cancel();
                return ValueTask.FromResult(AuditWriteResult.Rejected(AuditRejectionCode.InvalidContext));
            });

        var error = Assert.CatchAsync<OperationCanceledException>(async () =>
            await CreateAdapter(writer, logger)
                .RecordGroupCreatedAsync(ActorId, CourseId, GroupId, transaction.Object, cancellation.Token));
        Assert.That(error?.CancellationToken, Is.EqualTo(cancellation.Token));
        Assert.That(logger.Attempts, Is.EqualTo(1));
        transaction.VerifyNoOtherCalls();
    }

    [Test]
    public void UnexpectedWriterDefect_Propagates()
    {
        var writer = new Mock<ITransactionalAuditWriter>();
        var transaction = new Mock<DbTransaction>();
        var defect = new InvalidOperationException("Test writer defect.");
        writer.Setup(w => w.WriteAsync(It.IsAny<AuditEventDraft>(), Context, transaction.Object, default))
            .Returns(ValueTask.FromException<AuditWriteResult>(defect));

        var error = Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await CreateAdapter(writer).RecordGroupCreatedAsync(ActorId, CourseId, GroupId, transaction.Object));
        Assert.That(error, Is.SameAs(defect));
        transaction.VerifyNoOtherCalls();
    }

    [TestCase("Development")]
    [TestCase("Testing")]
    [TestCase("Production")]
    public async Task Host_UsesScopedCentralAdapter(string environment)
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
        var adapter = first.ServiceProvider.GetRequiredService<IGroupMutationAudit>();

        Assert.That(adapter, Is.TypeOf<TransactionalGroupAudit>());
        Assert.That(first.ServiceProvider.GetServices<IGroupMutationAudit>(), Is.EqualTo(new[] { adapter }));
        Assert.That(first.ServiceProvider.GetRequiredService<IGroupMutationAudit>(), Is.SameAs(adapter));
        Assert.That(second.ServiceProvider.GetRequiredService<IGroupMutationAudit>(), Is.Not.SameAs(adapter));
    }

    [Test]
    [Category("PostgreSql")]
    public async Task RealWriter_PersistsGroupAndAuditOnlyWhenCallerCommits()
    {
        var connection = Environment.GetEnvironmentVariable("TEAM21_GROUP_AUDIT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection))
        {
            Assert.Ignore("Set TEAM21_GROUP_AUDIT_TEST_POSTGRES to a disposable PostgreSQL database.");
            return;
        }

        var target = new NpgsqlConnectionStringBuilder(connection);
        Assert.That(target.Host, Is.EqualTo("127.0.0.1"));
        Assert.That(target.Database, Does.StartWith("team21_group_audit_"));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var ct = timeout.Token;
        var optionsBuilder = new DbContextOptionsBuilder<GroupsDbContext>();
        optionsBuilder.UseTeamNpgsql(connection, GroupsDbContext.SchemaName);
        var options = optionsBuilder.Options;
        await using var migration = new GroupsDbContext(options);
        await migration.Database.MigrateAsync(ct);
        await AuditPersistenceExtensions.MigrateAuditDatabaseAsync(connection, ct);
        var provider = new Mock<IAuditContextProvider>();
        var correlationId = $"group-audit-{Guid.NewGuid():N}";
        provider.Setup(p => p.GetCurrentContext()).Returns(Context with { CorrelationId = correlationId });
        var adapter = new TransactionalGroupAudit(new PostgresTransactionalAuditWriter(TimeProvider.System),
            provider.Object, new CapturingLogger());

        var rolledBackId = await WriteAsync(commit: false);
        var committedId = await WriteAsync(commit: true);

        await using var observer = new GroupsDbContext(options);
        Assert.That(await observer.Groups.AnyAsync(g => g.Id == rolledBackId, ct), Is.False);
        Assert.That(await observer.Groups.AnyAsync(g => g.Id == committedId, ct), Is.True);
        await using var auditDb = new NpgsqlConnection(connection);
        await auditDb.OpenAsync(ct);
        await using var query = new NpgsqlCommand("""
            SELECT resource_id FROM audit.audit_events
            WHERE correlation_id = @correlation AND event_type = @event
            """, auditDb);
        query.Parameters.AddWithValue("correlation", correlationId);
        query.Parameters.AddWithValue("event", AuditEventTypes.CourseGroupCreated);
        await using var reader = await query.ExecuteReaderAsync(ct);
        Assert.That(await reader.ReadAsync(ct), Is.True);
        Assert.That(reader.GetString(0), Is.EqualTo(committedId.ToString("D")));
        Assert.That(await reader.ReadAsync(ct), Is.False);

        async Task<Guid> WriteAsync(bool commit)
        {
            await using var db = new GroupsDbContext(options);
            await using var transaction = await db.BeginTransactionAsync(ct);
            var group = new Group { CourseId = CourseId, Name = Guid.NewGuid().ToString("N"), CreatedBy = ActorId };
            db.Groups.Add(group);
            await db.SaveChangesAsync(ct);
            var result = await adapter.RecordGroupCreatedAsync(ActorId, group.CourseId, group.Id, transaction.GetDbTransaction(), ct);
            Assert.That(result.IsSuccess, Is.True);
            Assert.That(db.Database.CurrentTransaction, Is.SameAs(transaction));
            if (commit)
                await transaction.CommitAsync(ct);
            else
                await transaction.RollbackAsync(ct);
            return group.Id;
        }
    }

    private static TransactionalGroupAudit CreateAdapter(
        Mock<ITransactionalAuditWriter> writer, ILogger<TransactionalGroupAudit>? logger = null)
    {
        var provider = new Mock<IAuditContextProvider>();
        provider.Setup(p => p.GetCurrentContext()).Returns(Context);
        return new TransactionalGroupAudit(writer.Object, provider.Object, logger ?? new CapturingLogger());
    }

    private sealed class CapturingLogger(TextWriter? output = null) : ILogger<TransactionalGroupAudit>
    {
        public int Attempts { get; private set; }
        public string? Message { get; private set; }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Attempts++;
            Message = formatter(state, exception);
            output?.WriteLine(Message);
        }
    }
}
