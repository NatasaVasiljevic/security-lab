using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Team21.Acc.Core.Common;
using Team21.Acc.Core.Groups;
using Team21.Acc.Core.Groups.Visibility;
using Team21.Acc.Core.Groups.Visibility.Interfaces;
using Team21.Acc.Core.Interfaces;
using Team21.Acc.Infrastructure.Groups.Data;
using Team21.Acc.Infrastructure.Groups.Services;

namespace Team21.Acc.Tests.Groups;

/// <summary>
/// BL-M2-01 on a real PostgreSQL server through Npgsql and the real EF Core save pipeline: a failing
/// command is wrapped by EF exactly as in production. Opt-in like <see cref="GroupPostgreSqlTests"/>
/// (TEAM21_ACC_TEST_POSTGRES, a disposable server; every test makes and drops its own database).
/// <para>
/// The failure is placed on the one write command of the service's save (or on the member list query)
/// by a command interceptor, after the real migrations and seed. A test cannot prove that every possible
/// commit failure rolls back; these prove the answer, the audit and what is left in the context.
/// </para>
/// </summary>
[Category("PostgreSql")]
public class GroupServiceDependencyFailurePostgreSqlTests
{
    private const string Unavailable = "Group management is temporarily unavailable.";
    private const string SecretDetail = "Host=db.internal;Password=synthetic-bl-m2-01";

    private DisposableGroupsDatabases _databases = null!;
    private DbContextOptions<GroupsDbContext> _options = null!;
    private Inputs _inputs = null!;
    private FailingCommand _commands = null!;
    private Guid _course;
    private Guid _teacher;
    private Guid _member;
    private Guid _newStudent;
    private Guid _group;

    public enum Operation
    {
        Create,
        Add,
        Remove
    }

    [SetUp]
    public async Task ValidWorld()
    {
        if (DisposableGroupsDatabases.ServerConnectionString is not { } server)
        {
            Assert.Ignore($"Set {DisposableGroupsDatabases.ConnectionVariable} to a dedicated PostgreSQL test server.");
            return;
        }

        _databases = new DisposableGroupsDatabases(server);
        _options = await _databases.CreateAsync();
        _course = Guid.NewGuid();
        _teacher = Guid.NewGuid();
        _member = Guid.NewGuid();
        _newStudent = Guid.NewGuid();
        _inputs = new Inputs(_course, _teacher);
        _commands = new FailingCommand();

        await using var db = new GroupsDbContext(_options);
        var group = new Group { CourseId = _course, Name = "Group A", CreatedBy = _teacher };
        db.Groups.Add(group);
        db.GroupMembers.Add(new GroupMember { GroupId = group.Id, UserId = _member, CreatedBy = _teacher });
        await db.SaveChangesAsync();
        _group = group.Id;
    }

    [TearDown]
    public async Task TearDown()
    {
        if (_databases is not null)
            await _databases.DisposeAsync();
    }

    // P01 (BL-SH-01). The connection breaks while the write command runs, inside the explicit
    // transaction and before the commit (EF wraps the Npgsql error in DbUpdateException). No COMMIT was
    // sent, so nothing is committed: plain Unavailable 503, no Audit call, no commit, nothing tracked.
    // (BL-M2-01 answered "unconfirmed" because SaveChanges was its own commit; commit-phase uncertainty
    // is in GroupServiceTransactionalAuditPostgreSqlTests.)
    [TestCase(Operation.Create)]
    [TestCase(Operation.Add)]
    [TestCase(Operation.Remove)]
    public async Task WriteWithoutServerAnswer_BeforeCommit_IsNotCommitted(Operation operation)
    {
        _commands.OnWrite(_ => throw new NpgsqlException(SecretDetail, new IOException(SecretDetail)));

        await AssertWriteFailureAsync(operation, Unavailable);
    }

    // P02. The server itself rejects the write command (a real PostgreSQL error, SQLSTATE 53300, raised
    // in place of the statement): the statement did not commit, plain Unavailable 503.
    [TestCase(Operation.Create)]
    [TestCase(Operation.Add)]
    [TestCase(Operation.Remove)]
    public async Task WriteRejectedByServer_IsUnavailable(Operation operation)
    {
        _commands.OnWrite(command =>
        {
            command.CommandText = "DO $$ BEGIN RAISE EXCEPTION 'synthetic outage' USING ERRCODE = '53300'; END $$";
            command.Parameters.Clear();
        });

        await AssertWriteFailureAsync(operation, Unavailable);
    }

    // P03. The member list query fails at the provider: Unavailable, never an empty member list.
    [Test]
    public async Task MemberListQueryFailure_IsUnavailableNotEmpty()
    {
        _commands.OnQuery("\"GroupMembers\"", () => new NpgsqlException(SecretDetail, new TimeoutException(SecretDetail)));
        await using var db = Db();

        var result = await Service(db).GetMembersAsync(_course, _group);

        Assert.That(result.IsSuccess, Is.False);
        Assert.That(result.Error!.Type, Is.EqualTo(ErrorType.Unavailable));
        Assert.That(result.Error.Message, Is.EqualTo(Unavailable));
        Assert.That(_commands.Failed, Is.EqualTo(1));
    }

    private async Task AssertWriteFailureAsync(Operation operation, string message)
    {
        var before = await SnapshotAsync();
        await using var db = Db();
        var service = Service(db);

        var result = operation switch
        {
            Operation.Create => ToResult(await service.CreateGroupAsync(_course, "New group")),
            Operation.Add => ToResult(await service.AddMemberAsync(_course, _group, _newStudent)),
            _ => await service.RemoveMemberAsync(_course, _group, _member)
        };

        Assert.That(_commands.Failed, Is.EqualTo(1), "the write command reached the provider and failed there");
        Assert.That(result.IsSuccess, Is.False);
        Assert.That(result.Error!.Type, Is.EqualTo(ErrorType.Unavailable));
        Assert.That(result.Error.Message, Is.EqualTo(message));
        Assert.That(_inputs.SuccessAudits, Is.Zero);
        Assert.That((_mutations.Calls, _commits.Attempts), Is.EqualTo((0, 0)), "neither Audit nor commit is reached");
        Assert.That(db.ChangeTracker.Entries(), Is.Empty);
        Assert.That(await db.SaveChangesAsync(), Is.Zero, "a later save on the same context writes nothing");
        Assert.That(await SnapshotAsync(), Is.EqualTo(before), "checked through a fresh connection");
    }

    private static Result ToResult<T>(Result<T> result) => result.IsSuccess ? Result.Success() : result.Error!;

    private GroupsDbContext Db() =>
        new(new DbContextOptionsBuilder<GroupsDbContext>(_options).AddInterceptors(_commands, _commits).Options);

    private GroupService Service(GroupsDbContext db) =>
        new(db, new FixedActor(_teacher), _inputs, _inputs, _inputs, _mutations, _denials, _inputs,
            new TestCorrelationContext("bl-m2-01-postgres"), NullLogger<GroupService>.Instance);

    private readonly RecordingGroupMutationAudit _mutations = new();
    private readonly RecordingGroupDenialAudit _denials = new();
    private readonly CommitCounter _commits = new();

    /// <summary>Counts commit attempts of the explicit transaction.</summary>
    private sealed class CommitCounter : DbTransactionInterceptor
    {
        public int Attempts { get; private set; }

        public override ValueTask<InterceptionResult> TransactionCommittingAsync(
            DbTransaction transaction, TransactionEventData eventData, InterceptionResult result,
            CancellationToken cancellationToken = default)
        {
            Attempts++;
            return ValueTask.FromResult(result);
        }
    }

    private async Task<string[]> SnapshotAsync()
    {
        await using var db = new GroupsDbContext(_options);
        var groups = await db.Groups.IgnoreQueryFilters().AsNoTracking()
            .Select(g => $"G {g.Id} {g.Name} {g.Status} {g.IsDeleted} {g.UpdatedAt}").ToListAsync();
        var members = await db.GroupMembers.IgnoreQueryFilters().AsNoTracking()
            .Select(m => $"M {m.Id} {m.GroupId} {m.UserId} {m.IsDeleted} {m.DeletedBy} {m.UpdatedAt}").ToListAsync();
        return [.. groups.Concat(members).Order(StringComparer.Ordinal)];
    }

    /// <summary>Acts once on the first matching command, then lets everything through.</summary>
    private sealed class FailingCommand : DbCommandInterceptor
    {
        private Action<DbCommand>? _onWrite;
        private (string Table, Func<Exception> Error)? _onQuery;

        public int Failed { get; private set; }

        public void OnWrite(Action<DbCommand> action) => _onWrite = action;

        public void OnQuery(string table, Func<Exception> error) => _onQuery = (table, error);

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Act(command);
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            Act(command);
            return ValueTask.FromResult(result);
        }

        public override Task CommandFailedAsync(DbCommand command, CommandErrorEventData eventData,
            CancellationToken cancellationToken = default)
        {
            Failed++;
            return Task.CompletedTask;
        }

        private void Act(DbCommand command)
        {
            var text = command.CommandText.TrimStart();
            if (_onWrite is { } write &&
                (text.StartsWith("INSERT", StringComparison.OrdinalIgnoreCase) ||
                 text.StartsWith("UPDATE", StringComparison.OrdinalIgnoreCase)))
            {
                _onWrite = null;
                write(command);
                return;
            }

            if (_onQuery is { } query &&
                text.StartsWith("SELECT", StringComparison.OrdinalIgnoreCase) &&
                text.Contains($"FROM groups.{query.Table}", StringComparison.Ordinal))
            {
                _onQuery = null;
                throw query.Error();
            }
        }
    }

    private sealed class FixedActor(Guid userId) : ICurrentActor
    {
        public Guid? UserId { get; } = userId;
        public bool IsAuthenticated => true;
    }

    /// <summary>The teacher teaches the course, every other account is an active student of it.</summary>
    private sealed class Inputs(Guid course, Guid teacher)
        : IAccountStatusReader, ICourseMembershipReader, ICourseStateReader, IAuditTrail
    {
        public int SuccessAudits { get; private set; }

        public Task<AccountStatus> GetStatusAsync(Guid accountId, CancellationToken ct = default) =>
            Task.FromResult(AccountStatus.Active);

        public Task<CourseMembership?> FindAsync(Guid accountId, Guid courseId, CancellationToken ct = default) =>
            Task.FromResult<CourseMembership?>(courseId != course ? null
                : new CourseMembership(course, accountId == teacher ? CourseRole.Teacher : CourseRole.Student, true, accountId == teacher));

        public Task<CourseState?> GetStateAsync(Guid courseId, CancellationToken ct = default) =>
            Task.FromResult<CourseState?>(courseId == course ? CourseState.Active : null);

        public Task RecordAsync(string action, Guid resourceId, AuditOutcome outcome, CancellationToken ct = default)
        {
            if (outcome == AuditOutcome.Success)
                SuccessAudits++;
            return Task.CompletedTask;
        }
    }
}
