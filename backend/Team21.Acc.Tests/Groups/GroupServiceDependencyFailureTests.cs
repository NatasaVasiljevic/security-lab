using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;
using Npgsql;
using Team21.Acc.Core.Common;
using Team21.Acc.Core.Groups;
using Team21.Acc.Core.Groups.Visibility;
using Team21.Acc.Core.Groups.Visibility.Interfaces;
using Team21.Acc.Core.Interfaces;
using Team21.Acc.Infrastructure.Common;
using Team21.Acc.Infrastructure.Groups.Data;
using Team21.Acc.Infrastructure.Groups.Services;

namespace Team21.Acc.Tests.Groups;

/// <summary>
/// BL-M2-01. How ACC-06 group management treats a failing dependency, unit level, through the real
/// <see cref="GroupService"/> and the real <see cref="GroupsDbContext"/> (EF in memory; F03 uses a real
/// Npgsql connection to a closed port, so no server is needed).
/// <para>
/// Kept apart:
/// an expected business failure keeps its answer (NotFound denial audited, Validation, Conflict);
/// a supported technical failure of a reader, query or save is Unavailable (503) with a fixed message,
/// never an allow, a denial, an empty list or a NotFound, and only the exception type is logged;
/// a save that failed leaves nothing tracked and writes no success audit; a save without an answer from
/// the server is reported as unconfirmed, not as failed;
/// a technical failure of the denial audit sink keeps the denial and logs the lost record;
/// a programming defect and the caller's own cancellation propagate.
/// The success audit after a save is unchanged (F13): that path is the open shared task BL-SH-01.
/// </para>
/// <para>
/// The readers here are doubles. The production ACC-02 membership adapter still turns some failures
/// into "no membership" (BL-M1-04, Member 1); these tests prove GroupService for a reader that fails.
/// </para>
/// </summary>
public class GroupServiceDependencyFailureTests
{
    private const string Unavailable = "Group management is temporarily unavailable.";
    private const string Unconfirmed = "The group change could not be confirmed.";
    private const string SecretDetail = "Host=db.internal;Password=synthetic-bl-m2-01";
    private const string Correlation = "bl-m2-01-dependency";

    private DbContextOptions<GroupsDbContext> _dbOptions = null!;
    private Inputs _inputs = null!;
    private RecordingLogger _log = null!;
    private FailingSave _save = null!;
    private Guid _course;
    private Guid _teacher;
    private Guid _member;
    private Guid _newStudent;
    private Guid _group;

    public enum Operation
    {
        Create,
        List,
        Get,
        Members,
        Add,
        Remove
    }

    public enum Dependency
    {
        TeacherAccount,
        TeacherMembership,
        CourseState,
        StudentMembership,
        StudentAccount,
        DenialAudit,
        SuccessAudit
    }

    public enum Failure
    {
        Database,
        Timeout,
        Http,
        DependencyCancellation,
        WrappedDatabase,
        ServerDefect,
        Defect
    }

    [SetUp]
    public async Task ValidWorld()
    {
        _course = Guid.NewGuid();
        _teacher = Guid.NewGuid();
        _member = Guid.NewGuid();
        _newStudent = Guid.NewGuid();
        _dbOptions = new DbContextOptionsBuilder<GroupsDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        _inputs = new Inputs(_course, _teacher, [_member, _newStudent]);
        _log = new RecordingLogger();
        _save = new FailingSave();

        // One active group with one member; the new student is enrolled but in no group
        await using var db = new GroupsDbContext(_dbOptions);
        var group = new Group { CourseId = _course, Name = "Group A", CreatedBy = _teacher };
        db.Groups.Add(group);
        db.GroupMembers.Add(new GroupMember { GroupId = group.Id, UserId = _member, CreatedBy = _teacher });
        await db.SaveChangesAsync();
        _group = group.Id;
    }

    // F01. A technical failure of any reader, at every place it is used, is Unavailable: not a denial
    // (no Denied audit), not a NotFound, not a Validation error blaming the input, and nothing changes.
    [TestCase(Operation.Create, Dependency.TeacherAccount)]
    [TestCase(Operation.List, Dependency.TeacherMembership)]
    [TestCase(Operation.Get, Dependency.TeacherAccount)]
    [TestCase(Operation.Members, Dependency.TeacherMembership)]
    [TestCase(Operation.Add, Dependency.TeacherMembership)]
    [TestCase(Operation.Remove, Dependency.TeacherAccount)]
    [TestCase(Operation.Create, Dependency.CourseState)]
    [TestCase(Operation.Add, Dependency.CourseState)]
    [TestCase(Operation.Remove, Dependency.CourseState)]
    [TestCase(Operation.Add, Dependency.StudentMembership)]
    [TestCase(Operation.Add, Dependency.StudentAccount)]
    public async Task ReaderFailure_ReturnsUnavailable_WithoutDenialOrChange(Operation operation, Dependency failing)
    {
        _inputs.Fail(failing, Failure.Database);
        var before = await SnapshotAsync();

        var result = await RunAsync(operation);

        AssertUnavailable(result, Unavailable);
        Assert.That(_inputs.Audit, Is.Empty, "a technical failure is neither a denial nor a success");
        Assert.That(await SnapshotAsync(), Is.EqualTo(before));
        AssertLoggedOnce(LogLevel.Warning, typeof(SyntheticDbException));
    }

    // F02. Every supported kind of technical failure is handled, the dependency's own cancellation
    // (a timeout inside the reader, not the caller's token) included.
    [TestCase(Failure.Timeout, typeof(TimeoutException))]
    [TestCase(Failure.Http, typeof(HttpRequestException))]
    [TestCase(Failure.DependencyCancellation, typeof(TaskCanceledException))]
    [TestCase(Failure.WrappedDatabase, typeof(InvalidOperationException))]
    public async Task SupportedTechnicalFailure_ReturnsUnavailable(Failure failure, Type loggedType)
    {
        _inputs.Fail(Dependency.StudentAccount, failure);

        var result = await RunAsync(Operation.Add, CancellationToken.None);

        AssertUnavailable(result, Unavailable);
        Assert.That(_inputs.Audit, Is.Empty);
        AssertLoggedOnce(LogLevel.Warning, loggedType);
    }

    // F03. A real Npgsql connection that cannot be opened: every database read is Unavailable, a list
    // is never an empty success, a lookup is never a NotFound.
    [TestCase(Operation.Create)]
    [TestCase(Operation.List)]
    [TestCase(Operation.Get)]
    [TestCase(Operation.Members)]
    [TestCase(Operation.Add)]
    [TestCase(Operation.Remove)]
    public async Task UnreachableDatabase_ReturnsUnavailable_NeverEmptyOrNotFound(Operation operation)
    {
        var unreachable = new DbContextOptionsBuilder<GroupsDbContext>();
        unreachable.UseTeamNpgsql(
            $"Host=127.0.0.1;Port=1;Database=t21_unreachable;Username=t21;Password=synthetic-bl-m2-01;Timeout=2",
            GroupsDbContext.SchemaName);
        await using var db = new GroupsDbContext(unreachable.Options);

        var result = await RunAsync(operation, db: db);

        AssertUnavailable(result, Unavailable);
        Assert.That(result.Value, Is.Null, "no list at all, not an empty one");
        Assert.That(_inputs.Audit, Is.Empty);
        Assert.That(_log.Entries, Has.Count.EqualTo(1));
        Assert.That(_log.Entries[0].Message, Does.Contain("Dependency: groups").And.Not.Contain("synthetic-bl-m2-01"));
        // Evidence of what the real provider threw (EF may wrap a transient Npgsql failure)
        TestContext.Out.WriteLine(_log.Entries[0].Message);
    }

    // F04. The server rejected the save with an ordinary error of an unavailability state (severity
    // ERROR, so the statement was rolled back): Unavailable, no success audit, nothing stored, and the
    // failed change cannot be written by a later save on the same context (the request scoped context
    // is shared). Also when EF's execution strategy wraps the transient error once more.
    [TestCase(Operation.Create, PostgresErrorCodes.SerializationFailure, false)]
    [TestCase(Operation.Add, PostgresErrorCodes.QueryCanceled, false)]
    [TestCase(Operation.Remove, PostgresErrorCodes.DeadlockDetected, false)]
    [TestCase(Operation.Add, PostgresErrorCodes.SerializationFailure, true)]
    public async Task SaveRejectedByServer_ReturnsUnavailable_AndForgetsTheChange(Operation operation, string sqlState, bool wrapped)
    {
        Exception error = new DbUpdateException("synthetic", new PostgresException(SecretDetail, "ERROR", "ERROR", sqlState));
        _save.Throw(wrapped ? new InvalidOperationException("synthetic transient wrapper", error) : error);

        await AssertSaveFailureAsync(operation, Unavailable, "NotSaved");
    }

    // F14. A server answer that does not settle the commit is not "not saved": 40003 statement
    // completion unknown, 08007 transaction resolution unknown, and a FATAL that ended the session
    // (57P01 admin shutdown). These are reported as unconfirmed.
    [TestCase(PostgresErrorCodes.StatementCompletionUnknown, "ERROR")]
    [TestCase(PostgresErrorCodes.TransactionResolutionUnknown, "ERROR")]
    [TestCase(PostgresErrorCodes.AdminShutdown, "FATAL")]
    public async Task SaveWithUnknownServerOutcome_ReturnsUnconfirmed(string sqlState, string severity)
    {
        _save.Throw(new DbUpdateException("synthetic", new PostgresException(SecretDetail, severity, severity, sqlState)));

        await AssertSaveFailureAsync(Operation.Add, Unconfirmed, "Unconfirmed");
    }

    // F15. A server error that is not an unavailability state is a defect in code, data or
    // configuration (42601 syntax error, 42P01 undefined table): it propagates on a read and on a save,
    // is not logged as an outage and is not answered with 503. A failed save still leaves nothing tracked.
    [TestCase(PostgresErrorCodes.SyntaxError)]
    [TestCase(PostgresErrorCodes.UndefinedTable)]
    public async Task ServerDefectState_Propagates_NotUnavailable(string sqlState)
    {
        _inputs.Fail(Dependency.StudentAccount, Failure.ServerDefect, sqlState);
        Assert.ThrowsAsync<PostgresException>(() => RunAsync(Operation.Add));

        _inputs.Fail(null, Failure.Database);
        _save.Throw(new DbUpdateException("synthetic", new PostgresException(SecretDetail, "ERROR", "ERROR", sqlState)));
        await using var db = TrackedDb();
        var before = await SnapshotAsync();

        Assert.ThrowsAsync<DbUpdateException>(() => RunAsync(Operation.Create, db: db));
        Assert.That(db.ChangeTracker.Entries(), Is.Empty);
        Assert.That(await SnapshotAsync(), Is.EqualTo(before));
        Assert.That(_inputs.Audit, Is.Empty);
        Assert.That(_log.Entries, Is.Empty, "a defect is not reported as a dependency outage");
    }

    // F05. No reply from the server (connection lost, timeout): the commit may have happened, so the
    // answer says the change could not be confirmed, not that it failed. Still no success audit and no
    // tracked change left behind. There is no automatic retry.
    [TestCase(Operation.Create, false)]
    [TestCase(Operation.Add, false)]
    [TestCase(Operation.Remove, false)]
    [TestCase(Operation.Add, true)]
    public async Task SaveWithoutServerAnswer_ReturnsUnconfirmed_AndForgetsTheChange(Operation operation, bool timeout)
    {
        _save.Throw(timeout
            ? new TimeoutException(SecretDetail)
            : new DbUpdateException("synthetic", new NpgsqlException(SecretDetail, new IOException(SecretDetail))));

        await AssertSaveFailureAsync(operation, Unconfirmed, "Unconfirmed");
    }

    // F06. Known save outcomes keep their meaning: the unique index is a Conflict, the concurrency token
    // of a parallel removal is NotFound. Neither is audited as success, neither leaves a tracked change.
    [TestCase(Operation.Create, ErrorType.Conflict)]
    [TestCase(Operation.Add, ErrorType.Conflict)]
    [TestCase(Operation.Remove, ErrorType.NotFound)]
    public async Task ExpectedSaveOutcome_KeepsItsAnswer(Operation operation, ErrorType expected)
    {
        _save.Throw(operation == Operation.Remove
            ? new DbUpdateConcurrencyException("synthetic")
            : new DbUpdateException("synthetic", new PostgresException("duplicate", "ERROR", "ERROR", PostgresErrorCodes.UniqueViolation)));
        await using var db = TrackedDb();
        var before = await SnapshotAsync();

        var result = await RunAsync(operation, db: db);

        Assert.That(result.IsSuccess, Is.False);
        Assert.That(result.Error!.Type, Is.EqualTo(expected));
        Assert.That(_inputs.Audit, Is.Empty);
        Assert.That(db.ChangeTracker.Entries(), Is.Empty);
        Assert.That(_log.Entries, Is.Empty, "an expected outcome is not an outage");
        Assert.That(await SnapshotAsync(), Is.EqualTo(before));
    }

    // F07. A constraint violation other than the unique index is a defect in data or code, not an
    // outage: it propagates, and the change is still not left tracked.
    [Test]
    public async Task OtherConstraintViolation_Propagates()
    {
        _save.Throw(new DbUpdateException("synthetic", new PostgresException(SecretDetail, "ERROR", "ERROR", PostgresErrorCodes.ForeignKeyViolation)));
        await using var db = TrackedDb();

        Assert.ThrowsAsync<DbUpdateException>(() => RunAsync(Operation.Add, db: db));
        Assert.That(db.ChangeTracker.Entries(), Is.Empty);
        Assert.That(_inputs.Audit, Is.Empty);
        Assert.That(_log.Entries, Is.Empty);
    }

    // F08. The caller's own cancellation is not a dependency failure: it propagates (before the save
    // and during it), it is not logged as an outage, and a cancelled save leaves nothing tracked.
    [Test]
    public async Task CallerCancellation_Propagates()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        _inputs.Fail(Dependency.TeacherMembership, Failure.DependencyCancellation);

        Assert.CatchAsync<OperationCanceledException>(() => RunAsync(Operation.Add, cancelled.Token));
        Assert.CatchAsync<OperationCanceledException>(() => RunAsync(Operation.List, cancelled.Token));

        using var duringSave = new CancellationTokenSource();
        _inputs.Fail(null, Failure.Database);
        _save.Throw(() =>
        {
            duringSave.Cancel();
            return new OperationCanceledException(duringSave.Token);
        });
        await using var db = TrackedDb();
        var before = await SnapshotAsync();

        Assert.CatchAsync<OperationCanceledException>(() => RunAsync(Operation.Create, duringSave.Token, db));
        Assert.That(db.ChangeTracker.Entries(), Is.Empty);
        Assert.That(await SnapshotAsync(), Is.EqualTo(before));
        Assert.That(_inputs.Audit, Is.Empty);
        Assert.That(_log.Entries, Is.Empty);
    }

    // F09. A programming defect in a reader is not a dependency failure: it propagates and is not
    // logged as an outage or answered as a denial.
    [TestCase(Dependency.TeacherMembership)]
    [TestCase(Dependency.StudentAccount)]
    public void ProgrammingDefect_Propagates(Dependency failing)
    {
        _inputs.Fail(failing, Failure.Defect);

        Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(Operation.Add));
        Assert.That(_log.Entries, Is.Empty);
        Assert.That(_inputs.Audit, Is.Empty);
    }

    // F10. A technical failure of the denial audit sink keeps the established denial (NotFound with the
    // usual message) and logs the lost record without the exception text.
    [TestCase(Operation.Create, Failure.Database, typeof(SyntheticDbException))]
    [TestCase(Operation.Remove, Failure.Timeout, typeof(TimeoutException))]
    public async Task DenialAuditFailure_KeepsDenial(Operation operation, Failure failure, Type loggedType)
    {
        _inputs.NotATeacher();
        _inputs.Fail(Dependency.DenialAudit, failure);
        var before = await SnapshotAsync();

        var result = await RunAsync(operation);

        Assert.That(result.IsSuccess, Is.False);
        Assert.That(result.Error!.Type, Is.EqualTo(ErrorType.NotFound));
        Assert.That(result.Error.Message, Is.EqualTo("Course not found."));
        Assert.That(await SnapshotAsync(), Is.EqualTo(before));
        AssertLoggedOnce(LogLevel.Error, loggedType);
        Assert.That(_log.Entries[0].Message, Does.Contain("denial audit record lost"));
    }

    // F11. A defect in the denial audit sink is not hidden.
    [Test]
    public void DenialAuditDefect_Propagates()
    {
        _inputs.NotATeacher();
        _inputs.Fail(Dependency.DenialAudit, Failure.Defect);

        Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(Operation.Add));
        Assert.That(_log.Entries, Is.Empty);
    }

    // F12. Control: with healthy dependencies the same world gives the ordinary answers, audited.
    [Test]
    public async Task HealthyDependencies_GiveOrdinaryAnswers()
    {
        var added = await RunAsync(Operation.Add);
        _inputs.NotATeacher();
        var denied = await RunAsync(Operation.Remove);

        Assert.That(added.IsSuccess, Is.True);
        Assert.That(denied.Error!.Type, Is.EqualTo(ErrorType.NotFound));
        Assert.That(_inputs.Audit, Is.EqualTo(new[]
        {
            ("group.member.add", AuditOutcome.Success),
            ("group.member.remove", AuditOutcome.Denied)
        }));
        Assert.That(_log.Entries, Is.Empty);
    }

    // F13. Open BL-SH-01 (shared, central transactional audit). The success audit runs after the save
    // and is unchanged here: its failure is neither swallowed as a full success nor reported as a failed
    // change. It propagates and the saved change stays saved. This pins today's behavior, it does not
    // claim the path is solved.
    [Test]
    public async Task SuccessAuditFailure_AfterSave_PropagatesAndKeepsTheSavedChange_OpenBlSh01()
    {
        _inputs.Fail(Dependency.SuccessAudit, Failure.Database);

        Assert.ThrowsAsync<SyntheticDbException>(() => RunAsync(Operation.Add));

        Assert.That(await SnapshotAsync(), Has.Some.Contain(_newStudent.ToString()), "the add was saved before the audit failed");
        Assert.That(_log.Entries, Is.Empty, "no outage is logged for an already saved change");
    }

    private async Task AssertSaveFailureAsync(Operation operation, string message, string outcome)
    {
        await using var db = TrackedDb();
        var before = await SnapshotAsync();

        var result = await RunAsync(operation, db: db);

        AssertUnavailable(result, message);
        Assert.That(_inputs.Audit, Is.Empty, "no success audit for a change that was not confirmed");
        Assert.That(db.ChangeTracker.Entries(), Is.Empty, "the failed change is not left tracked");
        Assert.That(await db.SaveChangesAsync(), Is.Zero, "a later save on the same context writes nothing");
        Assert.That(await SnapshotAsync(), Is.EqualTo(before), "checked through a fresh context");
        Assert.That(_log.Entries, Has.Count.EqualTo(1));
        var (level, logged, exception) = _log.Entries[0];
        Assert.Multiple(() =>
        {
            Assert.That(level, Is.EqualTo(LogLevel.Error));
            Assert.That(logged, Does.Contain($"Outcome: {outcome}").And.Contain(Correlation));
            Assert.That(logged, Does.Not.Contain(SecretDetail));
            Assert.That(exception, Is.Null);
        });
    }

    private Task<ResultView> RunAsync(Operation operation, CancellationToken ct = default, GroupsDbContext? db = null)
    {
        var context = db ?? new GroupsDbContext(_dbOptions);
        var service = new GroupService(context, new FixedActor(_teacher), _inputs, _inputs, _inputs, _inputs,
            new TestCorrelationContext(Correlation), _log);

        return operation switch
        {
            Operation.Create => View(service.CreateGroupAsync(_course, "New group", ct)),
            Operation.List => View(service.GetGroupsAsync(_course, ct)),
            Operation.Get => View(service.GetGroupAsync(_course, _group, ct)),
            Operation.Members => View(service.GetMembersAsync(_course, _group, ct)),
            Operation.Add => View(service.AddMemberAsync(_course, _group, _newStudent, ct)),
            _ => View(service.RemoveMemberAsync(_course, _group, _member, ct))
        };
    }

    private static async Task<ResultView> View<T>(Task<Result<T>> call)
    {
        var result = await call;
        return new ResultView(result.IsSuccess, result.Error, result.IsSuccess ? result.Value : null);
    }

    private static async Task<ResultView> View(Task<Result> call)
    {
        var result = await call;
        return new ResultView(result.IsSuccess, result.Error, null);
    }

    private GroupsDbContext TrackedDb() =>
        new(new DbContextOptionsBuilder<GroupsDbContext>(_dbOptions).AddInterceptors(_save).Options);

    // Every group and membership row, deleted ones included, through a fresh context
    private async Task<string[]> SnapshotAsync()
    {
        await using var db = new GroupsDbContext(_dbOptions);
        var groups = await db.Groups.IgnoreQueryFilters().AsNoTracking()
            .Select(g => $"G {g.Id} {g.Name} {g.Status} {g.IsDeleted}").ToListAsync();
        var members = await db.GroupMembers.IgnoreQueryFilters().AsNoTracking()
            .Select(m => $"M {m.Id} {m.GroupId} {m.UserId} {m.IsDeleted} {m.DeletedBy}").ToListAsync();
        return [.. groups.Concat(members).Order(StringComparer.Ordinal)];
    }

    private static void AssertUnavailable(ResultView result, string message)
    {
        Assert.That(result.IsSuccess, Is.False);
        Assert.That(result.Error!.Type, Is.EqualTo(ErrorType.Unavailable));
        Assert.That(result.Error.Message, Is.EqualTo(message));
    }

    private void AssertLoggedOnce(LogLevel expectedLevel, Type exceptionType)
    {
        Assert.That(_log.Entries, Has.Count.EqualTo(1));
        var (level, message, exception) = _log.Entries[0];
        Assert.Multiple(() =>
        {
            Assert.That(level, Is.EqualTo(expectedLevel));
            Assert.That(message, Does.Contain(exceptionType.FullName!).And.Contain(Correlation));
            Assert.That(message, Does.Not.Contain(SecretDetail), "the exception text stays out of the log");
            Assert.That(exception, Is.Null, "the exception object is not logged");
        });
    }

    public sealed record ResultView(bool IsSuccess, Error? Error, object? Value);

    private sealed class SyntheticDbException(string message) : DbException(message);

    private sealed class FixedActor(Guid userId) : ICurrentActor
    {
        public Guid? UserId { get; } = userId;
        public bool IsAuthenticated => true;
    }

    private sealed class RecordingLogger : ILogger<GroupService>
    {
        public List<(LogLevel Level, string Message, Exception? Exception)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception), exception));
    }

    /// <summary>Fails the next save once with the given exception, before anything reaches the store.</summary>
    private sealed class FailingSave : SaveChangesInterceptor
    {
        private Func<Exception>? _next;

        public void Throw(Exception exception) => _next = () => exception;

        public void Throw(Func<Exception> exception) => _next = exception;

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (_next is { } next)
            {
                _next = null;
                throw next();
            }

            return ValueTask.FromResult(result);
        }
    }

    /// <summary>
    /// The teacher is an active teacher of the course, the students are active students of it and the
    /// course is active. The selected dependency fails in the selected way; every exception message
    /// holds a fake secret.
    /// </summary>
    private sealed class Inputs(Guid course, Guid teacher, Guid[] students)
        : IAccountStatusReader, ICourseMembershipReader, ICourseStateReader, IAuditTrail
    {
        private Dependency? _failing;
        private Failure _failure;
        private string _sqlState = "";
        private bool _teacherIsMember = true;

        public List<(string Action, AuditOutcome Outcome)> Audit { get; } = [];

        public void Fail(Dependency? dependency, Failure failure, string sqlState = "") =>
            (_failing, _failure, _sqlState) = (dependency, failure, sqlState);

        public void NotATeacher() => _teacherIsMember = false;

        public Task<AccountStatus> GetStatusAsync(Guid accountId, CancellationToken ct = default) =>
            Answer(accountId == teacher ? Dependency.TeacherAccount : Dependency.StudentAccount, AccountStatus.Active, ct);

        public Task<CourseMembership?> FindAsync(Guid accountId, Guid courseId, CancellationToken ct = default)
        {
            CourseMembership? membership =
                courseId != course ? null
                : accountId == teacher && _teacherIsMember ? new CourseMembership(course, CourseRole.Teacher, true, true)
                : students.Contains(accountId) ? new CourseMembership(course, CourseRole.Student, true, false)
                : null;
            return Answer(accountId == teacher ? Dependency.TeacherMembership : Dependency.StudentMembership, membership, ct);
        }

        public Task<CourseState?> GetStateAsync(Guid courseId, CancellationToken ct = default) =>
            Answer<CourseState?>(Dependency.CourseState, courseId == course ? CourseState.Active : null, ct);

        public async Task RecordAsync(string action, Guid resourceId, AuditOutcome outcome, CancellationToken ct = default)
        {
            await Answer(outcome == AuditOutcome.Success ? Dependency.SuccessAudit : Dependency.DenialAudit, 0, ct);
            Audit.Add((action, outcome));
        }

        private Task<T> Answer<T>(Dependency dependency, T value, CancellationToken ct)
        {
            if (_failing != dependency)
                return Task.FromResult(value);
            if (ct.IsCancellationRequested)
                return Task.FromCanceled<T>(ct);

            Exception exception = _failure switch
            {
                Failure.Database => new SyntheticDbException(SecretDetail),
                Failure.Timeout => new TimeoutException(SecretDetail),
                Failure.Http => new HttpRequestException(SecretDetail),
                Failure.DependencyCancellation => new TaskCanceledException(SecretDetail),
                Failure.WrappedDatabase => new InvalidOperationException(SecretDetail, new SyntheticDbException(SecretDetail)),
                Failure.ServerDefect => new PostgresException(SecretDetail, "ERROR", "ERROR", _sqlState),
                _ => new InvalidOperationException(SecretDetail)
            };
            return Task.FromException<T>(exception);
        }
    }
}

/// <summary>A fixed correlation id for GroupService in unit tests (the host uses the request's id).</summary>
internal sealed class TestCorrelationContext(string correlationId = "t21-acc06-test") : ICorrelationContext
{
    public string CorrelationId { get; } = correlationId;
}
