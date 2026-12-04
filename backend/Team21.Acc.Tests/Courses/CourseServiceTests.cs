using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using Team21.Acc.Core.Common;
using Team21.Acc.Core.Courses;
using Team21.Acc.Core.Interfaces;
using Team21.Acc.Infrastructure.Courses.Data;
using Team21.Acc.Infrastructure.Courses.Services;
using Team21.Acc.Tests.Support;

namespace Team21.Acc.Tests.Courses;

public class CourseServiceTests
{
    private SqliteConnection _connection = null!;
    private CoursesDbContext _db = null!;
    private CommandFailure _command = null!;
    private TransactionFailure _transaction = null!;

    private static readonly Guid ManagerId =
        Guid.Parse("00000000-0000-0000-0000-000000000001");

    [SetUp]
    public async Task SetUp()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        await _connection.OpenAsync();
        _command = new CommandFailure();
        _transaction = new TransactionFailure();

        var options = new DbContextOptionsBuilder<CoursesDbContext>()
            .UseSqlite(_connection)
            .AddInterceptors(_command, _transaction)
            .Options;

        _db = new CoursesDbContext(options);
        await _db.Database.EnsureCreatedAsync();
    }

    [TearDown]
    public async Task TearDown()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Test]
    public async Task GetCourse_AllowedUser_ReturnsCourse()
    {
        // Arrange
        var course = CourseFixture.Create(
            "GET-TEST",
            "Networking Fundamentals",
            "Introduction to networking",
            ManagerId);

        _db.Courses.Add(course);
        await _db.SaveChangesAsync();

        var service = CreateService(ManagerId, true);

        // Act
        var result = await service.GetCourseAsync(course.Id);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value, Is.Not.Null);

        Assert.Multiple(() =>
        {
            Assert.That(result.Value!.Id, Is.EqualTo(course.Id));
            Assert.That(result.Value.Code, Is.EqualTo("GET-TEST"));
            Assert.That(result.Value.Name,
                Is.EqualTo("Networking Fundamentals"));
            Assert.That(result.Value.Status, Is.EqualTo("Active"));
        });
    }

    [Test]
    public async Task GetCourses_ReturnsSortedCoursesIncludingArchived()
    {
        // Arrange
        var courseB = CourseFixture.Create(
            "B-COURSE", "Second Course", null, ManagerId);

        var courseA = CourseFixture.Create(
            "A-COURSE", "First Course", null, ManagerId);

        Assert.That(courseB.Archive(ManagerId).IsSuccess, Is.True);

        _db.Courses.AddRange(courseB, courseA);
        await _db.SaveChangesAsync();

        var service = CreateService(ManagerId, true);

        // Act
        var result = await service.GetCoursesAsync();

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value, Is.Not.Null);

        var courses = result.Value!;

        Assert.That(courses, Has.Count.EqualTo(2));

        Assert.Multiple(() =>
        {
            Assert.That(
                courses.Select(c => c.Code).ToArray(),
                Is.EqualTo(new[] { "A-COURSE", "B-COURSE" }));

            Assert.That(
                courses.Single(c => c.Code == "B-COURSE").Status,
                Is.EqualTo("Archived"));
        });
    }

    [Test]
    public async Task GetCourse_AnonymousUser_ReturnsUnauthorized()
    {
        var course = CourseFixture.Create(
            "PRIVATE-101", "Private Course", null, ManagerId);

        _db.Courses.Add(course);
        await _db.SaveChangesAsync();

        var service = CreateService(null, true);

        var result = await service.GetCourseAsync(course.Id);

        Assert.That(result.Error?.Type,
            Is.EqualTo(ErrorType.Unauthorized));
    }

    [Test]
    public async Task GetCourses_AnonymousUser_ReturnsUnauthorized()
    {
        var service = CreateService(null, true);

        var result = await service.GetCoursesAsync();

        Assert.That(result.Error?.Type,
            Is.EqualTo(ErrorType.Unauthorized));
    }

    [Test]
    public async Task GetCourse_NonExistingCourse_ReturnsNotFound()
    {
        var service = CreateService(ManagerId, true);

        var result = await service.GetCourseAsync(Guid.NewGuid());

        Assert.That(result.Error?.Type,
            Is.EqualTo(ErrorType.NotFound));
    }

    [Test]
    public async Task GetCourse_UserWithoutPermission_ReturnsNotFound()
    {
        var course = CourseFixture.Create(
            "SECRET-101", "Protected Course", null, ManagerId);

        _db.Courses.Add(course);
        await _db.SaveChangesAsync();

        var service = CreateService(Guid.NewGuid(), false);

        var result = await service.GetCourseAsync(course.Id);

        Assert.That(result.Error?.Type,
            Is.EqualTo(ErrorType.NotFound));
    }

    [Test]
    public async Task GetCourses_UserWithoutPermission_ReturnsEmptyList()
    {
        var course = CourseFixture.Create(
            "HIDDEN-101", "Hidden Course", null, ManagerId);

        _db.Courses.Add(course);
        await _db.SaveChangesAsync();

        var service = CreateService(Guid.NewGuid(), false);

        var result = await service.GetCoursesAsync();

        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value, Is.Not.Null);
        Assert.That(result.Value, Is.Empty);
    }

    [Test]
    public async Task GetCourse_ArchivedCourse_IsStillReadable()
    {
        // Arrange
        var course = CourseFixture.Create(
            "ARCHIVED-GET",
            "Archived Networking Course",
            null,
            ManagerId);

        Assert.That(course.Archive(ManagerId).IsSuccess, Is.True);

        _db.Courses.Add(course);
        await _db.SaveChangesAsync();

        var service = CreateService(ManagerId, true);

        // Act
        var result = await service.GetCourseAsync(course.Id);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value, Is.Not.Null);

        var dto = result.Value!;

        Assert.Multiple(() =>
        {
            Assert.That(dto.Id, Is.EqualTo(course.Id));
            Assert.That(dto.Status, Is.EqualTo("Archived"));
            Assert.That(dto.ArchivedAt, Is.Not.Null);
        });
    }

    [Test]
    public async Task GetCourses_OnlyReturnsAuthorizedCourses()
    {
        // Arrange
        var allowedCourse = CourseFixture.Create(
            "ALLOWED-101", "Allowed Course", null, ManagerId);

        var hiddenCourse = CourseFixture.Create(
            "HIDDEN-102", "Hidden Course", null, ManagerId);

        _db.Courses.AddRange(allowedCourse, hiddenCourse);
        await _db.SaveChangesAsync();

        // User may view only allowedCourse.
        var service = CreateService(
            ManagerId,
            true,
            allowedCourse.Id);

        // Act
        var listResult = await service.GetCoursesAsync();
        var allowedResult = await service.GetCourseAsync(allowedCourse.Id);
        var hiddenResult = await service.GetCourseAsync(hiddenCourse.Id);

        // Assert
        Assert.That(listResult.IsSuccess, Is.True);
        Assert.That(listResult.Value, Is.Not.Null);

        var courses = listResult.Value!;

        Assert.Multiple(() =>
        {
            Assert.That(courses, Has.Count.EqualTo(1));
            Assert.That(courses[0].Id, Is.EqualTo(allowedCourse.Id));

            Assert.That(allowedResult.IsSuccess, Is.True);

            Assert.That(
                hiddenResult.Error?.Type,
                Is.EqualTo(ErrorType.NotFound));
        });
    }

    private CourseService CreateService(
        Guid? actorId,
        bool allowed,
        Guid? visibleCourseId = null,
        Func<CancellationToken, Task>? recordAudit = null,
        ICoursesDbContext? context = null,
        ILogger<CourseService>? logger = null)
    {
        var audit = new TestAuditTrail(recordAudit);
        return new CourseService(
            context ?? _db,
            new TestActor(actorId),
            new TestAuthorization(allowed, visibleCourseId),
            new TestCourseAudit(audit), logger);
    }

    [Test]
    public async Task DatabaseReadFailure_ReturnsUnavailableForEachOperation()
    {
        var service = CreateService(ManagerId, true);
        var courseId = Guid.NewGuid();
        _command.ReadError = new TimeoutException();

        var create = await service.CreateAsync(new("TECH-READ", "Test course", null));
        var archive = await service.ArchiveAsync(courseId);
        var detail = await service.GetCourseAsync(courseId);
        var list = await service.GetCoursesAsync();

        Assert.Multiple(() =>
        {
            Assert.That(create.Error?.Type, Is.EqualTo(ErrorType.Unavailable));
            Assert.That(archive.Error?.Type, Is.EqualTo(ErrorType.Unavailable));
            Assert.That(detail.Error?.Type, Is.EqualTo(ErrorType.Unavailable));
            Assert.That(list.Error?.Type, Is.EqualTo(ErrorType.Unavailable));
        });
        _command.ReadError = null;
        Assert.That(await _db.Courses.CountAsync(), Is.Zero);
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task Create_TechnicalWriteFailure_ReturnsUnavailableWithoutWriting(bool failAtBegin)
    {
        if (failAtBegin)
            _transaction.Error = new TimeoutException();
        else
            _command.WriteError = new TimeoutException();

        var auditCalls = 0;
        var service = CreateService(ManagerId, true, recordAudit: _ =>
        {
            auditCalls++;
            return Task.CompletedTask;
        });
        var result = await service.CreateAsync(new("TECH-WRITE", "Test course", null));

        Assert.Multiple(() =>
        {
            Assert.That(result.Error?.Type, Is.EqualTo(ErrorType.Unavailable));
            Assert.That(auditCalls, Is.Zero);
            Assert.That(_db.ChangeTracker.Entries(), Is.Empty);
            Assert.That(_db.Database.CurrentTransaction, Is.Null);
        });
        Assert.That(await _db.Courses.CountAsync(), Is.Zero);
    }

    [Test]
    public async Task Archive_AuditTimeout_RollsBackTheStatusChange()
    {
        var course = CourseFixture.Create("AUD-FAIL", "Test course", null, ManagerId);
        _db.Courses.Add(course);
        await _db.SaveChangesAsync();
        var service = CreateService(ManagerId, true, recordAudit: _ => Task.FromException(new TimeoutException()));

        var result = await service.ArchiveAsync(course.Id);

        Assert.Multiple(() =>
        {
            Assert.That(result.Error?.Type, Is.EqualTo(ErrorType.Unavailable));
            Assert.That(_db.ChangeTracker.Entries(), Is.Empty);
            Assert.That(_db.Database.CurrentTransaction, Is.Null);
        });
        var persisted = await _db.Courses.AsNoTracking().SingleAsync();
        Assert.That(persisted.Status, Is.EqualTo(CourseStatus.Active));
    }

    [Test]
    public async Task Create_CancellationAfterAudit_RollsBackWithoutCommitting()
    {
        using var cancellation = new CancellationTokenSource();
        var auditCalled = false;
        var service = CreateService(ManagerId, true, recordAudit: ct =>
        {
            auditCalled = true;
            Assert.That(ct, Is.EqualTo(cancellation.Token));
            cancellation.Cancel();
            return Task.CompletedTask;
        });

        var error = Assert.CatchAsync<OperationCanceledException>(() =>
            service.CreateAsync(new("CANCEL-AUD", "Test course", null), cancellation.Token));

        Assert.Multiple(() =>
        {
            Assert.That(auditCalled, Is.True);
            Assert.That(error?.CancellationToken, Is.EqualTo(cancellation.Token));
            Assert.That(_db.ChangeTracker.Entries(), Is.Empty);
            Assert.That(_db.Database.CurrentTransaction, Is.Null);
        });
        Assert.That(await _db.Courses.CountAsync(), Is.Zero);
    }

    [Test]
    public async Task DenialAuditTimeout_PreservesForbiddenAndNotFound()
    {
        var auditCalls = 0;
        var service = CreateService(ManagerId, false, recordAudit: _ =>
        {
            auditCalls++;
            return Task.FromException(new TimeoutException());
        });
        var create = await service.CreateAsync(new("DENIED-AUD", "Test course", null));
        var archive = await service.ArchiveAsync(Guid.NewGuid());

        Assert.Multiple(() =>
        {
            Assert.That(create.Error?.Type, Is.EqualTo(ErrorType.Forbidden));
            Assert.That(archive.Error?.Type, Is.EqualTo(ErrorType.NotFound));
            Assert.That(auditCalls, Is.EqualTo(2));
        });
        Assert.That(await _db.Courses.CountAsync(), Is.Zero);
    }

    [Test]
    public async Task Create_UnexpectedTransactionFailure_IsNotConvertedToAResult()
    {
        var defect = new InvalidOperationException("Unexpected transaction state.");
        _transaction.Error = defect;
        var service = CreateService(ManagerId, true);

        Assert.That(Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CreateAsync(new("DEFECT", "Test course", null))), Is.SameAs(defect));
        Assert.That(_db.ChangeTracker.Entries(), Is.Empty);
        Assert.That(await _db.Courses.CountAsync(), Is.Zero);
    }

    [Test]
    public async Task Create_ProgrammingDefectSurvivesDisposalFailure()
    {
        var defect = new InvalidOperationException("Invalid Audit state.");
        var logger = new RecordingLogger<CourseService>();
        var service = CreateService(ManagerId, true, recordAudit: _ => Task.FromException(defect),
            context: new CleanupFailureContext(_db), logger: logger);

        Assert.That(Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CreateAsync(new("DEFECT-CLEANUP", "Test course", null))), Is.SameAs(defect));

        AssertCleanupLog(logger.Entries.Single(), "transaction disposal", "not attempted");
        Assert.That(_db.ChangeTracker.Entries(), Is.Empty);
        Assert.That(_db.Database.CurrentTransaction, Is.Null);
        Assert.That(await _db.Courses.CountAsync(), Is.Zero);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task Create_EarlyDisposalFailurePreservesDefectAndBlocksContextReuse(bool failLogging)
    {
        using var destination = new StreamWriter(new MemoryStream());
        if (failLogging)
            destination.Dispose();

        var streamLogger = new StreamLogger(destination);
        var recordingLogger = new RecordingLogger<CourseService>();
        var context = new CleanupFailureContext(_db, failBeforeDisposal: true);
        var defect = new InvalidOperationException("Invalid Audit state.");
        var service = CreateService(ManagerId, true, recordAudit: _ => Task.FromException(defect),
            context: context, logger: failLogging ? streamLogger : recordingLogger);
        var request = new CreateCourseRequest("EARLY-DISPOSAL", "Test course", null);
        var courseId = Guid.NewGuid();

        try
        {
            Assert.That(Assert.ThrowsAsync<InvalidOperationException>(() => service.CreateAsync(request)),
                Is.SameAs(defect));
            var openTransaction = _db.Database.CurrentTransaction;
            Assert.That(openTransaction, Is.Not.Null);
            Assert.That(_db.ChangeTracker.Entries(), Is.Empty);

            var accesses = context.CourseAccesses;
            Assert.That(accesses, Is.GreaterThan(0));
            var create = await service.CreateAsync(request);
            var archive = await service.ArchiveAsync(courseId);
            var detail = await service.GetCourseAsync(courseId);
            var list = await service.GetCoursesAsync();

            Assert.Multiple(() =>
            {
                Assert.That(create.Error?.Type, Is.EqualTo(ErrorType.Unavailable));
                Assert.That(archive.Error?.Type, Is.EqualTo(ErrorType.Unavailable));
                Assert.That(detail.Error?.Type, Is.EqualTo(ErrorType.Unavailable));
                Assert.That(list.Error?.Type, Is.EqualTo(ErrorType.Unavailable));
                Assert.That(context.CourseAccesses, Is.EqualTo(accesses));
                Assert.That(_db.Database.CurrentTransaction, Is.SameAs(openTransaction));
            });

            if (failLogging)
                Assert.That(streamLogger.Attempts, Is.EqualTo(1));
            else
                AssertCleanupLog(recordingLogger.Entries.Single(), "transaction disposal", "not attempted");
        }
        finally
        {
            // The test owns the real EF context and releases its retained transaction.
            if (_db.Database.CurrentTransaction is { } transaction)
                await transaction.DisposeAsync();
        }

        Assert.That(_db.Database.CurrentTransaction, Is.Null);
        Assert.That(await _db.Courses.CountAsync(), Is.Zero);
    }

    [Test]
    public async Task Archive_ConcurrencyConflictSurvivesDisposalFailure()
    {
        var course = CourseFixture.Create("CONFLICT-CLEANUP", "Test course", null, ManagerId);
        _db.Courses.Add(course);
        await _db.SaveChangesAsync();
        _command.WriteError = new DbUpdateConcurrencyException();
        var logger = new RecordingLogger<CourseService>();
        var service = CreateService(ManagerId, true,
            context: new CleanupFailureContext(_db), logger: logger);

        var result = await service.ArchiveAsync(course.Id);

        Assert.That(result.Error?.Type, Is.EqualTo(ErrorType.Conflict));
        Assert.That(result.Error?.Message, Is.EqualTo("Course was modified concurrently. Please retry."));
        AssertCleanupLog(logger.Entries.Single(), "transaction disposal", "not attempted");
        Assert.That(_db.ChangeTracker.Entries(), Is.Empty);
        Assert.That(_db.Database.CurrentTransaction, Is.Null);
        Assert.That((await _db.Courses.AsNoTracking().SingleAsync()).Status, Is.EqualTo(CourseStatus.Active));
    }

    [Test]
    public async Task Create_CallerCancellationSurvivesDisposalFailure()
    {
        using var cancellation = new CancellationTokenSource();
        var logger = new RecordingLogger<CourseService>();
        var service = CreateService(ManagerId, true, recordAudit: ct =>
        {
            cancellation.Cancel();
            return Task.FromCanceled(ct);
        }, context: new CleanupFailureContext(_db), logger: logger);

        var error = Assert.CatchAsync<OperationCanceledException>(() =>
            service.CreateAsync(new("CANCEL-CLEANUP", "Test course", null), cancellation.Token));

        Assert.That(error?.CancellationToken, Is.EqualTo(cancellation.Token));
        AssertCleanupLog(logger.Entries.Single(), "transaction disposal", "not attempted");
        Assert.That(_db.ChangeTracker.Entries(), Is.Empty);
        Assert.That(_db.Database.CurrentTransaction, Is.Null);
        Assert.That(await _db.Courses.CountAsync(), Is.Zero);
    }

    [TestCase(false, false, 1)]
    [TestCase(true, false, 0)]
    [TestCase(false, true, 1)]
    public async Task Create_DisposalFailurePreservesCommitOutcome(
        bool failBeforeCommit, bool failAfterCommit, int expectedSavedCount)
    {
        _transaction.FailBeforeCommit = failBeforeCommit;
        _transaction.FailAfterCommit = failAfterCommit;
        var priorCommitAttempts = _transaction.CommitAttempts;
        var logger = new RecordingLogger<CourseService>();
        var service = CreateService(ManagerId, true,
            context: new CleanupFailureContext(_db), logger: logger);

        var result = await service.CreateAsync(new("COMMIT-CLEANUP", "Test course", null));

        var confirmed = !failBeforeCommit && !failAfterCommit;
        Assert.That(result.IsSuccess, Is.EqualTo(confirmed));
        if (!confirmed)
        {
            Assert.That(result.Error?.Type, Is.EqualTo(ErrorType.Unavailable));
            Assert.That(result.Error?.Message, Is.EqualTo("Course change commit could not be confirmed."));
            Assert.That(_db.ChangeTracker.Entries(), Is.Empty);
        }
        AssertCleanupLog(logger.Entries.Single(), "transaction disposal", confirmed ? "confirmed" : "unconfirmed");
        Assert.That(_transaction.CommitAttempts - priorCommitAttempts, Is.EqualTo(1));
        Assert.That(_db.Database.CurrentTransaction, Is.Null);
        Assert.That(await _db.Courses.CountAsync(), Is.EqualTo(expectedSavedCount));
    }

    private static void AssertCleanupLog(RecordedLog entry, string step, string commitState)
    {
        Assert.Multiple(() =>
        {
            Assert.That(entry.Level, Is.EqualTo(LogLevel.Error));
            Assert.That(entry.Fields["CleanupStep"], Is.EqualTo(step));
            Assert.That(entry.Fields["CommitState"], Is.EqualTo(commitState));
            Assert.That(entry.Fields["ErrorType"], Is.EqualTo(nameof(TimeoutException)));
            Assert.That(entry.Exception, Is.Null);
        });
    }

    [Test]
    public async Task Create_ValidRequest_CreatesCourse()
    {
        var service = CreateService(ManagerId, true);

        var result = await service.CreateAsync(
            new CreateCourseRequest(
                " oib-test ",
                "Test Course",
                "Description"));

        Assert.That(result.IsSuccess, Is.True);

        var saved = await _db.Courses.AsNoTracking().SingleAsync();

        Assert.Multiple(() =>
        {
            Assert.That(saved.Code, Is.EqualTo("OIB-TEST"));
            Assert.That(saved.Name, Is.EqualTo("Test Course"));
            Assert.That(saved.Status, Is.EqualTo(CourseStatus.Active));
            Assert.That(saved.CreatedBy, Is.EqualTo(ManagerId));
        });
    }

    [Test]
    public async Task Create_AnonymousUser_ReturnsUnauthorized()
    {
        var service = CreateService(null, true);

        var result = await service.CreateAsync(
            new CreateCourseRequest("TEST", "Test Course", null));

        Assert.That(result.Error?.Type, Is.EqualTo(ErrorType.Unauthorized));
        Assert.That(await _db.Courses.CountAsync(), Is.Zero);
    }

    [Test]
    public async Task Create_UserWithoutPermission_ReturnsForbidden()
    {
        var service = CreateService(Guid.NewGuid(), false);

        var result = await service.CreateAsync(
            new CreateCourseRequest("TEST", "Test Course", null));

        Assert.That(result.Error?.Type, Is.EqualTo(ErrorType.Forbidden));
        Assert.That(await _db.Courses.CountAsync(), Is.Zero);
    }

    [Test]
    public async Task Create_EmptyName_ReturnsValidationError()
    {
        var service = CreateService(ManagerId, true);

        var result = await service.CreateAsync(
            new CreateCourseRequest("TEST", "", null));

        Assert.That(result.Error?.Type, Is.EqualTo(ErrorType.Validation));
        Assert.That(await _db.Courses.CountAsync(), Is.Zero);
    }

    [Test]
    public async Task Create_DuplicateCode_ReturnsConflict()
    {
        _db.Courses.Add(
            CourseFixture.Create("TEST", "Original Course", null, ManagerId));

        await _db.SaveChangesAsync();

        var service = CreateService(ManagerId, true);

        var result = await service.CreateAsync(
            new CreateCourseRequest("test", "Duplicate Course", null));

        Assert.That(result.Error?.Type, Is.EqualTo(ErrorType.Conflict));
        Assert.That(await _db.Courses.CountAsync(), Is.EqualTo(1));
    }

    [Test]
    public async Task Archive_ValidRequest_ArchivesCourse()
    {
        var course = CourseFixture.Create(
            "ARCHIVE-TEST",
            "Archive Test",
            null,
            ManagerId);

        _db.Courses.Add(course);
        await _db.SaveChangesAsync();

        var service = CreateService(ManagerId, true);

        var result = await service.ArchiveAsync(course.Id);

        Assert.That(result.IsSuccess, Is.True);

        _db.ChangeTracker.Clear();

        var saved = await _db.Courses.SingleAsync();

        Assert.Multiple(() =>
        {
            Assert.That(saved.Status, Is.EqualTo(CourseStatus.Archived));
            Assert.That(saved.ArchivedAt, Is.Not.Null);
            Assert.That(saved.ArchivedBy, Is.EqualTo(ManagerId));
            Assert.That(saved.IsDeleted, Is.False);
        });
    }

    [Test]
public async Task Archive_UserWithoutPermission_ReturnsNotFound()
{
    var course = CourseFixture.Create(
        "ARCHIVE-DENIED",
        "Protected Course",
        null,
        ManagerId);

    _db.Courses.Add(course);
    await _db.SaveChangesAsync();

    var service = CreateService(Guid.NewGuid(), false);

    var result = await service.ArchiveAsync(course.Id);

    Assert.That(result.Error?.Type, Is.EqualTo(ErrorType.NotFound));

    _db.ChangeTracker.Clear();

    var saved = await _db.Courses.SingleAsync();

    Assert.Multiple(() =>
    {
        Assert.That(saved.Status, Is.EqualTo(CourseStatus.Active));
        Assert.That(saved.ArchivedAt, Is.Null);
        Assert.That(saved.ArchivedBy, Is.Null);
    });
}

    private sealed class TestAuditTrail(Func<CancellationToken, Task>? record = null) : IAuditTrail
    {
        public Task RecordAsync(string action, Guid resourceId, AuditOutcome outcome, CancellationToken ct = default) =>
            record?.Invoke(ct) ?? Task.CompletedTask;
    }

    private sealed class CommandFailure : DbCommandInterceptor
    {
        public Exception? ReadError { get; set; }
        public Exception? WriteError { get; set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            var error = eventData.CommandSource == CommandSource.SaveChanges ? WriteError : ReadError;
            return error is null
                ? ValueTask.FromResult(result)
                : ValueTask.FromException<InterceptionResult<DbDataReader>>(error);
        }
    }

    private sealed class TransactionFailure : DbTransactionInterceptor
    {
        public Exception? Error { get; set; }
        public bool FailBeforeCommit { get; set; }
        public bool FailAfterCommit { get; set; }
        public int CommitAttempts { get; private set; }

        public override ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(
            DbConnection connection, TransactionStartingEventData eventData,
            InterceptionResult<DbTransaction> result, CancellationToken cancellationToken = default) =>
            Error is { } error
                ? ValueTask.FromException<InterceptionResult<DbTransaction>>(error)
                : ValueTask.FromResult(result);

        public override ValueTask<InterceptionResult> TransactionCommittingAsync(
            DbTransaction transaction, TransactionEventData eventData, InterceptionResult result,
            CancellationToken cancellationToken = default)
        {
            CommitAttempts++;
            return FailBeforeCommit
                ? ValueTask.FromException<InterceptionResult>(new TimeoutException())
                : ValueTask.FromResult(result);
        }

        public override Task TransactionCommittedAsync(
            DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default) =>
            FailAfterCommit ? Task.FromException(new TimeoutException()) : Task.CompletedTask;
    }

    private sealed class StreamLogger(TextWriter destination) : ILogger<CourseService>
    {
        public int Attempts { get; private set; }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Attempts++;
            destination.WriteLine(formatter(state, exception));
        }
    }

    private sealed class CleanupFailureContext(CoursesDbContext db, bool failBeforeDisposal = false) : ICoursesDbContext
    {
        public int CourseAccesses { get; private set; }
        public ChangeTracker ChangeTracker => db.ChangeTracker;
        public DbSet<Course> Courses
        {
            get
            {
                CourseAccesses++;
                return db.Courses;
            }
        }

        public void ClearChangeTracker() => db.ClearChangeTracker();

        public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) =>
            db.SaveChangesAsync(cancellationToken);

        public async Task<IDbContextTransaction> BeginTransactionAsync(CancellationToken cancellationToken = default) =>
            new DisposalFailure(await db.BeginTransactionAsync(cancellationToken), failBeforeDisposal);
    }

    private sealed class DisposalFailure(IDbContextTransaction transaction, bool failBeforeDisposal)
        : IDbContextTransaction, IInfrastructure<DbTransaction>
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
            if (!failBeforeDisposal)
                await transaction.DisposeAsync();

            await ValueTask.FromException(new TimeoutException());
        }
    }

    private sealed class TestActor(Guid? userId) : ICurrentActor
    {
        public Guid? UserId => userId;

        public bool IsAuthenticated =>
            userId.HasValue && userId.Value != Guid.Empty;
    }

    private sealed class TestAuthorization(
        bool allowed,
        Guid? visibleCourseId = null)
        : ICourseAuthorization
    {
        public Task<Result<bool>> CanCreateAsync(
            Guid userId,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult<Result<bool>>(allowed);
        }

        public Task<Result<bool>> CanArchiveAsync(
            Guid userId,
            Guid courseId,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult<Result<bool>>(allowed);
        }

        public Task<Result<bool>> CanViewAsync(
            Guid userId,
            Guid courseId,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult<Result<bool>>(
                allowed &&
                (visibleCourseId is null || visibleCourseId == courseId));
        }
    }

    [Test]
public async Task Archive_NonExistingCourse_ReturnsNotFound()
{
    var service = CreateService(ManagerId, true);

    var result = await service.ArchiveAsync(Guid.NewGuid());

    Assert.That(result.Error?.Type, Is.EqualTo(ErrorType.NotFound));
}

[Test]
public async Task Archive_Twice_IsIdempotent()
{
    var course = CourseFixture.Create(
        "ARCHIVE-TWICE",
        "Idempotency Test",
        null,
        ManagerId);

    _db.Courses.Add(course);
    await _db.SaveChangesAsync();

    var service = CreateService(ManagerId, true);

    // First archive
    var firstResult = await service.ArchiveAsync(course.Id);

    Assert.That(firstResult.IsSuccess, Is.True);

    _db.ChangeTracker.Clear();

    var firstSaved = await _db.Courses.SingleAsync();

    var originalArchivedAt = firstSaved.ArchivedAt;
    var originalArchivedBy = firstSaved.ArchivedBy;

    // Second archive
    var secondResult = await service.ArchiveAsync(course.Id);

    Assert.That(secondResult.IsSuccess, Is.True);

    _db.ChangeTracker.Clear();

    var secondSaved = await _db.Courses.SingleAsync();

    Assert.Multiple(() =>
    {
        Assert.That(secondSaved.Status,
            Is.EqualTo(CourseStatus.Archived));

        Assert.That(secondSaved.ArchivedAt,
            Is.EqualTo(originalArchivedAt));

        Assert.That(secondSaved.ArchivedBy,
            Is.EqualTo(originalArchivedBy));

        Assert.That(secondSaved.IsDeleted, Is.False);
    });

    Assert.That(await _db.Courses.CountAsync(), Is.EqualTo(1));
}
}
