using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Team21.Acc.Core.Common;
using Team21.Acc.Core.Groups;
using Team21.Acc.Core.Groups.Interfaces;
using Team21.Acc.Core.Groups.Visibility;
using Team21.Acc.Core.Groups.Visibility.Interfaces;
using Team21.Acc.Core.Interfaces;
using Team21.Acc.Infrastructure.Common;
using Team21.Acc.Infrastructure.Groups.Data;
using Team21.Acc.Infrastructure.Groups.Services;

namespace Team21.Acc.Tests.Groups;

/// <summary>
/// BL-SH-01-M2. The transaction of a group mutation and its central Audit record, unit level, through
/// the real <see cref="GroupService"/> and the real <see cref="GroupsDbContext"/> on SQLite in memory
/// (a real relational transaction). The central Audit is Member 1's interface; here an explicit double.
/// <para>
/// Phases: open the transaction, save, record Audit in that transaction, check cancellation, commit.
/// Before the commit nothing is committed; while committing, only an ordinary server error proves the
/// commit failed, anything else is unconfirmed; after a confirmed commit the answer is success, whatever
/// the cleanup does. A failed cleanup makes the service stop using its context.
/// </para>
/// <para>
/// Faults are injected by EF interceptors and context wrappers. An interceptor that throws before the
/// COMMIT reaches the database proves the answer and the cleanup, not a real lost acknowledgement; the
/// after-commit case (<see cref="AcknowledgementLostAfterCommit_IsUnconfirmedAndNotRetried"/>) really
/// commits first. PostgreSQL atomicity is proven in GroupServiceTransactionalAuditPostgreSqlTests.
/// </para>
/// </summary>
public class GroupServiceTransactionTests
{
    private const string Unavailable = "Group management is temporarily unavailable.";
    private const string Unconfirmed = "The group change could not be confirmed.";
    private const string NotRecorded = "Group change could not be recorded.";
    private const string SecretDetail = "Host=db.internal;Password=synthetic-bl-sh-01";
    private const string Correlation = "bl-sh-01-transaction";

    private SqliteGroupsDatabase _sqlite = null!;
    private RecordingGroupMutationAudit _mutations = null!;
    private RecordingGroupDenialAudit _denials = null!;
    private TransactionFaults _faults = null!;
    private RecordingLogger _log = null!;
    private Readers _readers = null!;
    private Guid _course;
    private Guid _teacher;
    private Guid _member;
    private Guid _newStudent;
    private Guid _group;

    public enum Mutation
    {
        Create,
        Add,
        Remove
    }

    [SetUp]
    public async Task ValidWorld()
    {
        _course = Guid.NewGuid();
        _teacher = Guid.NewGuid();
        _member = Guid.NewGuid();
        _newStudent = Guid.NewGuid();
        _sqlite = new SqliteGroupsDatabase();
        _mutations = new RecordingGroupMutationAudit();
        _denials = new RecordingGroupDenialAudit();
        _faults = new TransactionFaults();
        _log = new RecordingLogger();
        _readers = new Readers(_course, _teacher);

        await using var db = new GroupsDbContext(_sqlite.Options);
        var group = new Group { CourseId = _course, Name = "Group A", CreatedBy = _teacher };
        db.Groups.Add(group);
        db.GroupMembers.Add(new GroupMember { GroupId = group.Id, UserId = _member, CreatedBy = _teacher });
        await db.SaveChangesAsync();
        _group = group.Id;
    }

    [TearDown]
    public void DropDatabase() => _sqlite.Dispose();

    // T01. Success: the Audit double receives the exact transaction that carries the change, while it is
    // still open, and sees the uncommitted change through it; the commit follows; exactly one record.
    [TestCase(Mutation.Create)]
    [TestCase(Mutation.Add)]
    [TestCase(Mutation.Remove)]
    public async Task Success_RecordsAuditInTheSameOpenTransaction_ThenCommits(Mutation mutation)
    {
        var seenInsideTransaction = -1L;
        _mutations.AfterRecord = () =>
        {
            var transaction = _mutations.Transactions.Last();
            using var probe = transaction.Connection!.CreateCommand();
            probe.Transaction = transaction;
            probe.CommandText = mutation switch
            {
                Mutation.Create => "SELECT count(*) FROM \"Groups\" WHERE \"Name\" = 'New group'",
                Mutation.Add => $"SELECT count(*) FROM \"GroupMembers\" WHERE \"UserId\" = '{_newStudent.ToString().ToUpperInvariant()}'",
                _ => $"SELECT count(*) FROM \"GroupMembers\" WHERE \"UserId\" = '{_member.ToString().ToUpperInvariant()}' AND \"IsDeleted\" = 1"
            };
            seenInsideTransaction = (long)probe.ExecuteScalar()!;
        };
        await using var db = Db();

        var result = await RunAsync(mutation, db);

        Assert.That(result.IsSuccess, Is.True);
        Assert.That(_faults.Started, Has.Count.EqualTo(1));
        Assert.That(_mutations.Transactions.Single(), Is.SameAs(_faults.Started.Single()), "the very transaction of the change");
        Assert.That(seenInsideTransaction, Is.EqualTo(1), "Audit runs after the save, inside the open transaction");
        Assert.That(_faults.CommitAttempts, Is.EqualTo(1));
        Assert.That(_mutations.Records, Is.EqualTo(new[] { Expected(mutation) }));
        Assert.That(_denials.Records, Is.Empty, "a successful mutation records no denial");
        Assert.That(await PersistedAsync(mutation), Is.True, "committed, checked through a fresh connection");
        Assert.That(_log.Entries, Is.Empty);
    }

    // T02. A technical failure opening the transaction: nothing was saved, Audit is not asked, 503.
    [TestCase(Mutation.Create)]
    [TestCase(Mutation.Remove)]
    public async Task BeginTransactionFailure_IsUnavailableAndChangesNothing(Mutation mutation)
    {
        _faults.FailBegin = () => new NpgsqlException(SecretDetail, new TimeoutException(SecretDetail));
        await using var db = Db();
        var before = await SnapshotAsync();

        var result = await RunAsync(mutation, db);

        AssertUnavailable(result, Unavailable);
        Assert.That((_mutations.Calls, _faults.CommitAttempts), Is.EqualTo((0, 0)));
        Assert.That(db.ChangeTracker.Entries(), Is.Empty);
        Assert.That(await db.SaveChangesAsync(), Is.Zero, "a later save writes nothing");
        Assert.That(await SnapshotAsync(), Is.EqualTo(before));
        AssertLogged("Phase: Begin", "Outcome: NotSaved");
    }

    // T03. The caller cancels after the Audit record and before the commit: the cancellation propagates,
    // no commit is attempted and nothing is persisted (the recorded Audit row was in the same transaction).
    [TestCase(Mutation.Create)]
    [TestCase(Mutation.Add)]
    [TestCase(Mutation.Remove)]
    public async Task CallerCancellationBeforeCommit_PropagatesWithoutCommit(Mutation mutation)
    {
        using var caller = new CancellationTokenSource();
        _mutations.AfterRecord = caller.Cancel;
        await using var db = Db();
        var before = await SnapshotAsync();

        Assert.CatchAsync<OperationCanceledException>(() => RunAsync(mutation, db, caller.Token));

        Assert.That(_faults.CommitAttempts, Is.Zero, "no commit after the caller cancelled");
        Assert.That(db.ChangeTracker.Entries(), Is.Empty);
        Assert.That(await SnapshotAsync(), Is.EqualTo(before));
        Assert.That(_log.Entries, Is.Empty, "a cancellation is not an outage");
    }

    // T04. The caller cancels while the commit runs: the cancellation propagates; it is not turned into a
    // 503 and not into a claimed rollback. (The interceptor cancels before the COMMIT reaches SQLite.)
    [Test]
    public async Task CallerCancellationDuringCommit_Propagates()
    {
        using var caller = new CancellationTokenSource();
        _faults.FailCommit = () =>
        {
            caller.Cancel();
            return new OperationCanceledException(caller.Token);
        };
        await using var db = Db();

        Assert.CatchAsync<OperationCanceledException>(() => RunAsync(Mutation.Add, db, caller.Token));

        Assert.That(_faults.CommitAttempts, Is.EqualTo(1), "one commit attempt, no retry");
        Assert.That(db.ChangeTracker.Entries(), Is.Empty);
        Assert.That(_log.Entries, Is.Empty);
    }

    // T05. A technical failure while committing without a server answer (connection, timeout, FATAL,
    // 08xxx, 40003): the outcome is unknown, so 503 "could not be confirmed", never a claimed rollback,
    // and the commit is not retried. Here the fault happens before the COMMIT reaches the database, so
    // nothing is persisted; the test proves the answer, the single attempt and the cleanup.
    [TestCase(Mutation.Create, "io")]
    [TestCase(Mutation.Add, "timeout")]
    [TestCase(Mutation.Remove, PostgresErrorCodes.StatementCompletionUnknown)]
    [TestCase(Mutation.Add, PostgresErrorCodes.TransactionResolutionUnknown)]
    [TestCase(Mutation.Add, PostgresErrorCodes.AdminShutdown)]
    public async Task CommitWithUnknownOutcome_IsUnconfirmed(Mutation mutation, string fault)
    {
        _faults.FailCommit = () => fault switch
        {
            "io" => new NpgsqlException(SecretDetail, new IOException(SecretDetail)),
            "timeout" => new TimeoutException(SecretDetail),
            PostgresErrorCodes.AdminShutdown => new PostgresException(SecretDetail, "FATAL", "FATAL", fault),
            _ => new PostgresException(SecretDetail, "ERROR", "ERROR", fault)
        };
        await using var db = Db();

        var result = await RunAsync(mutation, db);

        AssertUnavailable(result, Unconfirmed);
        Assert.That(_faults.CommitAttempts, Is.EqualTo(1), "no retry of an uncertain commit");
        Assert.That(_mutations.Records, Has.Length.EqualTo(1), "Audit was recorded in the transaction before the commit");
        Assert.That(db.ChangeTracker.Entries(), Is.Empty);
        AssertLogged("Phase: Commit", "Outcome: Unconfirmed");
    }

    // T06. The server answers the COMMIT with an ordinary error (severity ERROR, e.g. 40001): the commit
    // failed for sure, so the answer is plain Unavailable (not "unconfirmed").
    [Test]
    public async Task CommitRejectedByServer_IsNotSaved()
    {
        _faults.FailCommit = () => new PostgresException(SecretDetail, "ERROR", "ERROR", PostgresErrorCodes.SerializationFailure);
        await using var db = Db();
        var before = await SnapshotAsync();

        var result = await RunAsync(Mutation.Add, db);

        AssertUnavailable(result, Unavailable);
        Assert.That(await SnapshotAsync(), Is.EqualTo(before));
        AssertLogged("Phase: Commit", "Outcome: NotSaved");
    }

    // T07. The COMMIT really happens and only its acknowledgement is lost (the interceptor fails after the
    // commit completed): the change and its Audit record are persisted, yet the service cannot know it and
    // answers "could not be confirmed"; it does not retry, so there is exactly one change.
    [Test]
    public async Task AcknowledgementLostAfterCommit_IsUnconfirmedAndNotRetried()
    {
        _faults.FailAfterCommit = () => new NpgsqlException(SecretDetail, new IOException(SecretDetail));
        await using var db = Db();

        var result = await RunAsync(Mutation.Add, db);

        AssertUnavailable(result, Unconfirmed);
        Assert.That(_faults.CommitAttempts, Is.EqualTo(1));
        Assert.That(await PersistedAsync(Mutation.Add), Is.True, "the commit had happened");
        await using var read = new GroupsDbContext(_sqlite.Options);
        Assert.That(await read.GroupMembers.CountAsync(m => m.UserId == _newStudent), Is.EqualTo(1), "exactly one, no retry");
        AssertLogged("Phase: Commit", "Outcome: Unconfirmed");
    }

    // T08. A confirmed commit stays a success when the cleanup fails afterwards; the failure is logged
    // (type and commit state only) and the service stops using its context.
    [Test]
    public async Task ConfirmedCommitThenDisposalFailure_StaysSuccess()
    {
        await using var inner = Db();
        var db = new CleanupFailureContext(inner) { FailDisposal = true };
        var service = Service(db);

        var result = await View(service.AddMemberAsync(_course, _group, _newStudent));

        Assert.That(result.IsSuccess, Is.True, "the commit was confirmed");
        Assert.That(await PersistedAsync(Mutation.Add), Is.True);
        AssertLogged("transaction disposal failed", "CommitState: Confirmed");
        await AssertServiceStopsUsingContextAsync(service, db);
    }

    // T09. A failed mutation followed by a failed cleanup keeps the original answer (503 "could not be
    // recorded"); the disposal failure does not replace it, and the service stops using its context.
    [Test]
    public async Task FailedMutationThenDisposalFailure_KeepsOriginalAnswer()
    {
        _mutations.Answer = () => Error.Unavailable(NotRecorded);
        await using var inner = Db();
        var db = new CleanupFailureContext(inner) { FailDisposal = true };
        var service = Service(db);
        var before = await SnapshotAsync();

        var result = await View(service.AddMemberAsync(_course, _group, _newStudent));

        AssertUnavailable(result, NotRecorded);
        Assert.That(await SnapshotAsync(), Is.EqualTo(before));
        AssertLogged("transaction disposal failed", "CommitState: NotAttempted");
        await AssertServiceStopsUsingContextAsync(service, db);
    }

    // T10. The change tracker cannot be cleared after a failed mutation: the original answer stays and
    // the service stops using the context, so the pending change can never be saved by this service.
    [Test]
    public async Task TrackerCleanupFailure_KeepsOriginalAnswerAndBlocksContext()
    {
        _mutations.Answer = () => Error.Unavailable(NotRecorded);
        await using var inner = Db();
        var db = new CleanupFailureContext(inner) { FailTrackerClear = true };
        var service = Service(db);
        var before = await SnapshotAsync();

        var result = await View(service.CreateGroupAsync(_course, "New group"));

        AssertUnavailable(result, NotRecorded);
        Assert.That(await SnapshotAsync(), Is.EqualTo(before), "nothing was committed");
        AssertLogged("change tracker clear failed", "CommitState: NotAttempted");
        await AssertServiceStopsUsingContextAsync(service, db);
    }

    // T11. The logger fails while reporting a cleanup failure: the primary outcome still stands.
    [Test]
    public async Task LoggerFailureDuringCleanup_KeepsOutcome()
    {
        _log.ThrowOn = "failed. Operation";
        await using var inner = Db();
        var db = new CleanupFailureContext(inner) { FailDisposal = true };
        var service = Service(db);

        var result = await View(service.RemoveMemberAsync(_course, _group, _member));

        Assert.That(result.IsSuccess, Is.True, "the confirmed removal is still reported");
        Assert.That(await PersistedAsync(Mutation.Remove), Is.True);
        await AssertServiceStopsUsingContextAsync(service, db);
    }

    // T12. The central transactional Audit is mandatory: GroupService cannot be built without it, the
    // constructor has no optional fallback, and the old logging trail alone does not satisfy it.
    [Test]
    public void TransactionalAuditDependency_IsMandatory()
    {
        var parameter = typeof(GroupService).GetConstructors().Single().GetParameters()
            .Single(p => p.ParameterType == typeof(IGroupMutationAudit));
        Assert.That(parameter.IsOptional || parameter.HasDefaultValue, Is.False);

        var services = new ServiceCollection();
        services.AddScoped<IGroupsDbContext>(_ => new GroupsDbContext(_sqlite.Options));
        services.AddSingleton<ICurrentActor>(new FixedActor(_teacher));
        services.AddSingleton<ICourseMembershipReader>(_readers);
        services.AddSingleton<IAccountStatusReader>(_readers);
        services.AddSingleton<ICourseStateReader>(_readers);
        services.AddSingleton<IAuditTrail>(_readers);
        services.AddSingleton<ICorrelationContext>(new TestCorrelationContext());
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddScoped<GroupService>();
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        Assert.Throws<InvalidOperationException>(() => scope.ServiceProvider.GetRequiredService<GroupService>(),
            "only the logging trail is registered, so no GroupService can be built");
    }

    private async Task AssertServiceStopsUsingContextAsync(GroupService service, CleanupFailureContext db)
    {
        var accesses = db.Accesses;
        var answers = new[]
        {
            await View(service.CreateGroupAsync(_course, "Another group")),
            await View(service.GetGroupsAsync(_course)),
            await View(service.GetGroupAsync(_course, _group)),
            await View(service.GetMembersAsync(_course, _group)),
            await View(service.AddMemberAsync(_course, _group, Guid.NewGuid())),
            await View(service.RemoveMemberAsync(_course, _group, _member))
        };

        foreach (var answer in answers)
            AssertUnavailable(answer, Unavailable);
        Assert.That(db.Accesses, Is.EqualTo(accesses), "none of the six methods touched the context again");
    }

    private GroupMutationRecord Expected(Mutation mutation) => mutation switch
    {
        Mutation.Create => new GroupMutationRecord(RecordingGroupMutationAudit.GroupCreated, _teacher, _course,
            _mutations.Records.Single().Group, null),
        Mutation.Add => new GroupMutationRecord(RecordingGroupMutationAudit.MemberAdded, _teacher, _course, _group, _newStudent),
        _ => new GroupMutationRecord(RecordingGroupMutationAudit.MemberRemoved, _teacher, _course, _group, _member)
    };

    private async Task<bool> PersistedAsync(Mutation mutation)
    {
        await using var read = new GroupsDbContext(_sqlite.Options);
        return mutation switch
        {
            Mutation.Create => await read.Groups.AnyAsync(g => g.Name == "New group"),
            Mutation.Add => await read.GroupMembers.AnyAsync(m => m.UserId == _newStudent),
            _ => await read.GroupMembers.IgnoreQueryFilters([TeamDbContextBase.SoftDeleteFilter])
                .AnyAsync(m => m.UserId == _member && m.IsDeleted)
        };
    }

    private async Task<string[]> SnapshotAsync()
    {
        await using var db = new GroupsDbContext(_sqlite.Options);
        var groups = await db.Groups.IgnoreQueryFilters().AsNoTracking()
            .Select(g => $"G {g.Id} {g.Name} {g.Status} {g.IsDeleted}").ToListAsync();
        var members = await db.GroupMembers.IgnoreQueryFilters().AsNoTracking()
            .Select(m => $"M {m.Id} {m.GroupId} {m.UserId} {m.IsDeleted} {m.DeletedBy}").ToListAsync();
        return [.. groups.Concat(members).Order(StringComparer.Ordinal)];
    }

    private GroupsDbContext Db() =>
        new(new DbContextOptionsBuilder<GroupsDbContext>(_sqlite.Options).AddInterceptors(_faults).Options);

    private GroupService Service(IGroupsDbContext db) =>
        new(db, new FixedActor(_teacher), _readers, _readers, _readers, _mutations, _denials, _readers,
            new TestCorrelationContext(Correlation), _log);

    private Task<Answer> RunAsync(Mutation mutation, GroupsDbContext db, CancellationToken ct = default)
    {
        var service = Service(db);
        return mutation switch
        {
            Mutation.Create => View(service.CreateGroupAsync(_course, "New group", ct)),
            Mutation.Add => View(service.AddMemberAsync(_course, _group, _newStudent, ct)),
            _ => View(service.RemoveMemberAsync(_course, _group, _member, ct))
        };
    }

    private static async Task<Answer> View<T>(Task<Result<T>> call)
    {
        var result = await call;
        return new Answer(result.IsSuccess, result.Error);
    }

    private static async Task<Answer> View(Task<Result> call)
    {
        var result = await call;
        return new Answer(result.IsSuccess, result.Error);
    }

    private static void AssertUnavailable(Answer result, string message)
    {
        Assert.That(result.IsSuccess, Is.False);
        Assert.That(result.Error!.Type, Is.EqualTo(ErrorType.Unavailable));
        Assert.That(result.Error.Message, Is.EqualTo(message));
    }

    private void AssertLogged(params string[] parts)
    {
        var entry = _log.Entries.SingleOrDefault(e => parts.All(e.Message.Contains));
        Assert.That(entry.Message, Is.Not.Null, $"expected a log entry with: {string.Join(", ", parts)}");
        Assert.That(entry.Message, Does.Contain(Correlation).And.Not.Contain(SecretDetail));
        Assert.That(entry.Exception, Is.Null, "the exception object is not logged");
    }

    public sealed record Answer(bool IsSuccess, Error? Error);

    private sealed class FixedActor(Guid userId) : ICurrentActor
    {
        public Guid? UserId { get; } = userId;
        public bool IsAuthenticated => true;
    }

    private sealed class RecordingLogger : ILogger<GroupService>
    {
        public List<(LogLevel Level, string Message, Exception? Exception)> Entries { get; } = [];
        public string? ThrowOn { get; set; }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            var message = formatter(state, exception);
            if (ThrowOn is { } part && message.Contains(part))
                throw new InvalidOperationException("synthetic logger failure");
            Entries.Add((logLevel, message, exception));
        }
    }

    /// <summary>Records the transactions that start and injects faults around the commit.</summary>
    private sealed class TransactionFaults : DbTransactionInterceptor
    {
        public List<DbTransaction> Started { get; } = [];
        public int CommitAttempts { get; private set; }
        public Func<Exception>? FailBegin { get; set; }
        public Func<Exception>? FailCommit { get; set; }
        public Func<Exception>? FailAfterCommit { get; set; }

        public override ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(
            DbConnection connection, TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result,
            CancellationToken cancellationToken = default) =>
            FailBegin is { } fail
                ? ValueTask.FromException<InterceptionResult<DbTransaction>>(fail())
                : ValueTask.FromResult(result);

        public override ValueTask<DbTransaction> TransactionStartedAsync(
            DbConnection connection, TransactionEndEventData eventData, DbTransaction result,
            CancellationToken cancellationToken = default)
        {
            Started.Add(result);
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult> TransactionCommittingAsync(
            DbTransaction transaction, TransactionEventData eventData, InterceptionResult result,
            CancellationToken cancellationToken = default)
        {
            CommitAttempts++;
            return FailCommit is { } fail
                ? ValueTask.FromException<InterceptionResult>(fail())
                : ValueTask.FromResult(result);
        }

        public override Task TransactionCommittedAsync(
            DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default) =>
            FailAfterCommit is { } fail ? Task.FromException(fail()) : Task.CompletedTask;
    }

    /// <summary>
    /// The real context, with a transaction whose disposal fails and a tracker clear that fails on demand.
    /// Counts every use, so a blocked service can be shown not to touch it again.
    /// </summary>
    private sealed class CleanupFailureContext(GroupsDbContext db) : IGroupsDbContext
    {
        public bool FailDisposal { get; init; }
        public bool FailTrackerClear { get; init; }
        public int Accesses { get; private set; }

        public DbSet<Group> Groups { get { Accesses++; return db.Groups; } set => db.Groups = value; }
        public DbSet<GroupMember> GroupMembers { get { Accesses++; return db.GroupMembers; } set => db.GroupMembers = value; }
        public DbSet<MaterialAudience> MaterialAudiences { get { Accesses++; return db.MaterialAudiences; } set => db.MaterialAudiences = value; }
        public DbSet<GroupMaterialAccess> GroupMaterialAccesses { get { Accesses++; return db.GroupMaterialAccesses; } set => db.GroupMaterialAccesses = value; }
        public ChangeTracker ChangeTracker { get { Accesses++; return db.ChangeTracker; } }

        public void ClearChangeTracker()
        {
            Accesses++;
            if (FailTrackerClear)
                throw new InvalidOperationException("synthetic tracker failure");
            db.ClearChangeTracker();
        }

        public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            Accesses++;
            return db.SaveChangesAsync(cancellationToken);
        }

        public async Task<IDbContextTransaction> BeginTransactionAsync(CancellationToken cancellationToken = default)
        {
            Accesses++;
            var transaction = await db.BeginTransactionAsync(cancellationToken);
            return FailDisposal ? new DisposalFailure(transaction) : transaction;
        }
    }

    private sealed class DisposalFailure(IDbContextTransaction transaction) : IDbContextTransaction, IInfrastructure<DbTransaction>
    {
        public Guid TransactionId => transaction.TransactionId;
        DbTransaction IInfrastructure<DbTransaction>.Instance => transaction.GetDbTransaction();

        public void Commit() => transaction.Commit();
        public Task CommitAsync(CancellationToken cancellationToken = default) => transaction.CommitAsync(cancellationToken);
        public void Rollback() => transaction.Rollback();
        public Task RollbackAsync(CancellationToken cancellationToken = default) => transaction.RollbackAsync(cancellationToken);
        public void Dispose() => transaction.Dispose();

        public async ValueTask DisposeAsync()
        {
            await transaction.DisposeAsync();
            await ValueTask.FromException(new TimeoutException("synthetic disposal failure"));
        }
    }

    /// <summary>The teacher teaches the course; the students are active students of it; denials are kept.</summary>
    private sealed class Readers(Guid course, Guid teacher)
        : IAccountStatusReader, ICourseMembershipReader, ICourseStateReader, IAuditTrail
    {
        public List<(string Action, AuditOutcome Outcome)> Audit { get; } = [];

        public Task<AccountStatus> GetStatusAsync(Guid accountId, CancellationToken ct = default) =>
            Task.FromResult(AccountStatus.Active);

        public Task<CourseMembership?> FindAsync(Guid accountId, Guid courseId, CancellationToken ct = default) =>
            Task.FromResult<CourseMembership?>(
                courseId != course ? null
                : accountId == teacher ? new CourseMembership(course, CourseRole.Teacher, true, true)
                : new CourseMembership(course, CourseRole.Student, true, false));

        public Task<CourseState?> GetStateAsync(Guid courseId, CancellationToken ct = default) =>
            Task.FromResult<CourseState?>(courseId == course ? CourseState.Active : null);

        public Task RecordAsync(string action, Guid resourceId, AuditOutcome outcome, CancellationToken ct = default)
        {
            Audit.Add((action, outcome));
            return Task.CompletedTask;
        }
    }
}
