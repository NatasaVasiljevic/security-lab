using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using Team21.Acc.Core.Common;
using Team21.Acc.Core.Courses;
using Team21.Acc.Core.Interfaces;
using Team21.Acc.Infrastructure.Common;
using Team21.Acc.Infrastructure.Courses.Data;
using Team21.Acc.Infrastructure.Courses.Services;
using Team21.Acc.Tests.Support;

namespace Team21.Acc.Tests.Courses;

public partial class CoursePostgreSqlTests
{
    [Test]
    [Category("PostgreSql")]
    public async Task MigrationArchiveAndConstraintsWorkOnPostgreSql()
    {
        // Opt-in only: use a dedicated test database. Migrations remain; test rows are rolled back.
        var connectionString = ReadTestConnectionString();
        if (connectionString is null)
            return;

        await using var db = new CoursesDbContext(CreateOptions(connectionString));
        await db.Database.MigrateAsync();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var course = CourseFixture.Create(Guid.NewGuid().ToString("N"), "PostgreSQL OIB test", "History must survive", Guid.NewGuid());
        db.Courses.Add(course);
        await db.SaveChangesAsync();
        var createdAt = course.CreatedAt;
        var actor = Guid.NewGuid();
        Assert.That(course.Archive(actor).IsSuccess, Is.True);
        await db.SaveChangesAsync();
        db.ClearChangeTracker();

        var stored = await db.Courses.SingleAsync(item => item.Id == course.Id);
        Assert.Multiple(() =>
        {
            Assert.That(stored.CanEnroll, Is.False);
            Assert.That(stored.IsDeleted, Is.False);
            Assert.That(stored.CreatedAt, Is.EqualTo(createdAt).Within(TimeSpan.FromMicroseconds(1)));
            Assert.That(stored.ArchivedBy, Is.EqualTo(actor));
            Assert.That(stored.ArchivedAt!.Value.Kind, Is.EqualTo(DateTimeKind.Utc));
        });

        var error = Assert.ThrowsAsync<PostgresException>(async () =>
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE courses.\"Courses\" SET \"ArchivedAt\" = NULL WHERE \"Id\" = {course.Id}"));
        Assert.That(error!.SqlState, Is.EqualTo(PostgresErrorCodes.CheckViolation));
        // Dispose rolls back the test transaction, including after the rejected statement.
    }

    [Test]
    [Category("PostgreSql")]
    public async Task ConcurrentCreationWithSameNormalizedCodeReturnsConflict()
    {
        var connectionString = ReadTestConnectionString();
        if (connectionString is null)
            return;

        var target = new NpgsqlConnectionStringBuilder(connectionString);
        Assert.That(target.Host == "127.0.0.1" && !string.IsNullOrEmpty(target.Database), Is.True,
            "Concurrent creation requires a named, disposable loopback PostgreSQL test database.");

        var options = CreateOptions(connectionString);
        await using var db = new CoursesDbContext(options);
        await db.Database.MigrateAsync();

        var concurrentOptions = new DbContextOptionsBuilder<CoursesDbContext>(options)
            .AddInterceptors(new ConcurrentCourseInsertGate())
            .Options;
        await using var firstDb = new CoursesDbContext(concurrentOptions);
        await using var secondDb = new CoursesDbContext(concurrentOptions);
        var creator = new CourseCreator(Guid.NewGuid());
        var audit = new TestCourseAudit(creator);
        var first = new CourseService(firstDb, creator, creator, audit);
        var second = new CourseService(secondDb, creator, creator, audit);
        var code = ("RACE-" + Guid.NewGuid().ToString("N"))[..Course.MaxCodeLength].ToUpperInvariant();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        try
        {
            var results = await Task.WhenAll(
                first.CreateAsync(new CreateCourseRequest($" {code.ToLowerInvariant()} ", "First", null), deadline.Token),
                second.CreateAsync(new CreateCourseRequest(code, "Second", null), deadline.Token));
            var stored = await db.Courses.IgnoreQueryFilters()
                .Where(course => course.Code == code).Select(course => course.Id).ToListAsync(deadline.Token);

            Assert.That(results.Count(result => result.IsSuccess), Is.EqualTo(1));
            Assert.That(results.Count(result => result.Error?.Type == ErrorType.Conflict), Is.EqualTo(1));
            Assert.That(stored, Is.EqualTo(new[] { results.Single(result => result.IsSuccess).Value!.Id }));
        }
        finally
        {
            await db.Courses.IgnoreQueryFilters().Where(course => course.Code == code).ExecuteDeleteAsync();
        }
    }

    private static string? ReadTestConnectionString()
    {
        var connectionString = Environment.GetEnvironmentVariable("TEAM21_ACC_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            Assert.Ignore("Set TEAM21_ACC_TEST_POSTGRES to a dedicated PostgreSQL test database.");
            return null;
        }

        return connectionString;
    }

    private static DbContextOptions<CoursesDbContext> CreateOptions(string connectionString)
    {
        var options = new DbContextOptionsBuilder<CoursesDbContext>();
        options.UseTeamNpgsql(connectionString, CoursesDbContext.SchemaName);
        return options.Options;
    }

    private sealed class ConcurrentCourseInsertGate : SaveChangesInterceptor
    {
        private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _arrivals;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            // Both creates must pass the existence check before either insert can run.
            if (Interlocked.Increment(ref _arrivals) == 2)
                _ready.TrySetResult();

            await _ready.Task.WaitAsync(cancellationToken);
            return result;
        }
    }

    private sealed class CourseCreator(Guid actorId) : ICurrentActor, ICourseAuthorization, IAuditTrail
    {
        public Guid? UserId => actorId;
        public bool IsAuthenticated => true;

        public Task<Result<bool>> CanCreateAsync(Guid userId, CancellationToken cancellationToken = default) =>
            Task.FromResult<Result<bool>>(userId == actorId);

        public Task<Result<bool>> CanArchiveAsync(Guid userId, Guid courseId, CancellationToken cancellationToken = default) =>
            Task.FromResult<Result<bool>>(false);

        public Task<Result<bool>> CanViewAsync(Guid userId, Guid courseId, CancellationToken cancellationToken = default) =>
            Task.FromResult<Result<bool>>(false);

        public Task RecordAsync(string action, Guid resourceId, AuditOutcome outcome, CancellationToken ct = default) =>
            Task.CompletedTask;
    }
}
