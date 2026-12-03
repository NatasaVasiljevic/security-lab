using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Platform.Api.Modules.Team21.Integration;
using Platform.Audit.Composition;
using Platform.Audit.Contracts;
using Platform.Membership.Application;
using Platform.Membership.Contracts;
using Platform.Membership.Domain;
using Platform.Membership.Infrastructure.Persistence;
using Team21.Acc.Core.Courses;
using Team21.Acc.Infrastructure.Common;
using Team21.Acc.Infrastructure.Courses.Data;
using Testcontainers.PostgreSql;

namespace Platform.Membership.Tests.Persistence;

[TestFixture]
[Category("Integration")]
[NonParallelizable]
public sealed class CourseEnrollmentLockPostgresTests
{
    private const string RuntimeRole = "m108_membership";
    private const string FunctionOwner = "m108_lock_owner";
    private const string ArchiveRole = "m108_archive";
    private const string Outsider = "m108_outsider";
    private const string CoursesMigrator = "m108_courses_migrator";

    private readonly PostgreSqlContainer database = new PostgreSqlBuilder("postgres:17-alpine")
        .WithDatabase("team21_m108")
        .WithUsername("m108_migration")
        .WithPassword(Guid.NewGuid().ToString("N"))
        .WithEnvironment("TEAM21_COURSE_LOCK_OWNER", FunctionOwner)
        .WithEnvironment("MEMBERSHIP_RUNTIME_ROLE", RuntimeRole)
        .Build();

    private readonly string runtimePassword = Guid.NewGuid().ToString("N");
    private readonly string outsiderPassword = Guid.NewGuid().ToString("N");
    private readonly string archivePassword = Guid.NewGuid().ToString("N");
    private readonly string migrationPassword = Guid.NewGuid().ToString("N");
    private MembershipContexts runtime = null!;
    private string outsiderConnection = null!;
    private string archiveConnection = null!;
    private string migrationConnection = null!;
    private string bootstrapScript = null!;
    private readonly PostgresTransactionalAuditWriter audit = new(TimeProvider.System);

    [OneTimeSetUp]
    public async Task InitializeAsync()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var ct = deadline.Token;
        await database.StartAsync(ct);
        var owner = database.GetConnectionString();
        await ExecuteAsAdministratorAsync($"""
            CREATE ROLE {CoursesMigrator} LOGIN NOINHERIT PASSWORD '{migrationPassword}';
            GRANT CONNECT, CREATE ON DATABASE team21_m108 TO {CoursesMigrator};
            """, ct);
        migrationConnection = ConnectionFor(CoursesMigrator, migrationPassword);
        await using var courses = Courses(migrationConnection);
        await using var memberships = new MembershipContexts(owner).CreateDbContext();
        await courses.Database.MigrateAsync(ct);
        await memberships.Database.MigrateAsync(ct);
        await AuditPersistenceExtensions.MigrateAuditDatabaseAsync(owner, ct);

        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(ct);
        await using var grants = new NpgsqlCommand($"""
            CREATE ROLE {RuntimeRole} LOGIN NOINHERIT PASSWORD '{runtimePassword}';
            CREATE ROLE {Outsider} LOGIN NOINHERIT PASSWORD '{outsiderPassword}';
            CREATE ROLE {ArchiveRole} LOGIN NOINHERIT PASSWORD '{archivePassword}';
            CREATE ROLE m108_role_a NOLOGIN;
            CREATE ROLE m108_role_b NOLOGIN;
            GRANT CONNECT ON DATABASE team21_m108 TO {RuntimeRole}, {Outsider}, {ArchiveRole};
            GRANT USAGE ON SCHEMA membership, audit TO {RuntimeRole};
            GRANT SELECT, INSERT ON membership."CourseMembers", audit.audit_events TO {RuntimeRole};
            GRANT USAGE ON SCHEMA courses TO {Outsider}, {ArchiveRole};
            GRANT SELECT ("Id"), UPDATE ("Status", "ArchivedAt", "ArchivedBy")
                ON courses."Courses" TO {ArchiveRole};
            """, connection);
        await grants.ExecuteNonQueryAsync(ct);

        outsiderConnection = ConnectionFor(Outsider, outsiderPassword);
        archiveConnection = ConnectionFor(ArchiveRole, archivePassword);
        Assert.That(await CanExecuteAsync(outsiderConnection, ct), Is.False,
            "The Courses migration must revoke PUBLIC access before bootstrap.");
        bootstrapScript = await File.ReadAllTextAsync(
            Path.Combine(TestContext.CurrentContext.TestDirectory, "bootstrap-course-enrollment-lock.sql"), ct);
        await BootstrapAsync(ct);
        runtime = new MembershipContexts(ConnectionFor(RuntimeRole, runtimePassword));
    }

    [OneTimeTearDown]
    public async Task CleanupAsync() => await database.DisposeAsync();

    [TestCase(false)]
    [TestCase(true)]
    public async Task Archive_holds_the_row_until_commit_or_waiter_cancellation(bool cancel)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var enrollmentDeadline = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
        var ct = deadline.Token;
        var (member, context) = await NewEnrollmentAsync(ct);
        await using var archive = new NpgsqlConnection(archiveConnection);
        await archive.OpenAsync(ct);
        await using var transaction = await archive.BeginTransactionAsync(ct);
        await ArchiveAsync(archive, transaction, member, ct);

        var observed = new ObservedLock();
        var store = new EfMembershipStore(runtime, audit, observed);
        var enrollment = store.AddAsync(member, context, enrollmentDeadline.Token).AsTask();
        try
        {
            await AssertBlockedAsync(transaction, await observed.Pid.Task.WaitAsync(ct), ct);
            if (cancel)
            {
                await enrollmentDeadline.CancelAsync();
                var cancelled = Assert.CatchAsync<OperationCanceledException>(async () => await enrollment);
                Assert.That(cancelled?.CancellationToken, Is.EqualTo(enrollmentDeadline.Token));
                await transaction.RollbackAsync(ct);
            }
            else
            {
                await transaction.CommitAsync(ct);
                Assert.That(await enrollment.WaitAsync(ct), Is.EqualTo(AddMemberResult.CourseArchived));
            }
        }
        finally
        {
            await enrollmentDeadline.CancelAsync();
        }

        await AssertCountsAsync(member, context, 0, ct);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task Enrollment_holds_the_row_until_membership_and_audit_finish(bool rejectAudit)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = deadline.Token;
        var (member, context) = await NewEnrollmentAsync(ct);
        var gatedAudit = new GatedAudit(audit, rejectAudit);
        var store = new EfMembershipStore(runtime, gatedAudit, new Team21CourseEnrollmentLock());
        await using var archive = new NpgsqlConnection(archiveConnection);
        await archive.OpenAsync(ct);
        await using var transaction = await archive.BeginTransactionAsync(ct);
        var enrollment = store.AddAsync(member, context, ct).AsTask();
        Task<int> pendingArchive;
        try
        {
            var enrollmentTransaction = await gatedAudit.Transaction.Task.WaitAsync(ct);
            pendingArchive = ArchiveAsync(archive, transaction, member, ct);
            await AssertBlockedAsync(enrollmentTransaction, archive.ProcessID, ct);
        }
        finally
        {
            gatedAudit.Finish.TrySetResult();
        }

        Assert.That(await enrollment.WaitAsync(ct),
            Is.EqualTo(rejectAudit ? AddMemberResult.AuditUnavailable : AddMemberResult.Added));
        Assert.That(await pendingArchive.WaitAsync(ct), Is.EqualTo(1));
        await transaction.CommitAsync(ct);
        await AssertCountsAsync(member, context, rejectAudit ? 0 : 1, ct);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task Missing_or_deleted_course_cannot_create_membership(bool deleted)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = deadline.Token;
        var (member, context) = await NewEnrollmentAsync(ct, missing: !deleted, deleted: deleted);
        var store = new EfMembershipStore(runtime, audit, new Team21CourseEnrollmentLock());

        Assert.That(await store.AddAsync(member, context, ct), Is.EqualTo(AddMemberResult.CourseNotFound));
        await AssertCountsAsync(member, context, 0, ct);
    }

    [Test]
    public async Task Only_membership_runtime_can_execute_function_without_course_update_access()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = deadline.Token;
        var (member, context) = await NewEnrollmentAsync(ct);
        await using var connection = new NpgsqlConnection(outsiderConnection);
        await connection.OpenAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(ct);
        var adapter = new Team21CourseEnrollmentLock();
        var error = Assert.ThrowsAsync<PostgresException>(async () =>
            await adapter.LockForEnrollmentAsync(member.CourseId, tx, ct));
        Assert.That(error?.SqlState, Is.EqualTo(PostgresErrorCodes.InsufficientPrivilege));
        await tx.RollbackAsync(ct);
        Assert.That(await CanExecuteAsync(outsiderConnection, ct), Is.False);

        await using var owner = new NpgsqlConnection(database.GetConnectionString());
        await owner.OpenAsync(ct);
        await using var permissions = new NpgsqlCommand($"""
            SELECT NOT pg_catalog.has_any_column_privilege('{RuntimeRole}', 'courses."Courses"', 'UPDATE')
                AND pg_catalog.has_function_privilege('{RuntimeRole}', f.oid, 'EXECUTE')
                AND f.prosecdef AND NOT r.rolcanlogin
                AND f.proconfig = ARRAY['search_path=pg_catalog, pg_temp']
            FROM pg_catalog.pg_proc f JOIN pg_catalog.pg_roles r ON f.proowner = r.oid
            WHERE f.oid = 'courses.lock_course_for_enrollment(uuid)'::pg_catalog.regprocedure
                AND r.rolname = '{FunctionOwner}'
            """, owner);
        Assert.That(await permissions.ExecuteScalarAsync(ct), Is.EqualTo(true));

        var unavailable = new EfMembershipStore(new MembershipContexts(outsiderConnection), audit, adapter);
        Assert.That(await unavailable.AddAsync(member, context, ct), Is.EqualTo(AddMemberResult.Unavailable));
        await AssertCountsAsync(member, context, 0, ct);
    }

    [TestCase("GRANT UPDATE (\"Status\") ON courses.\"Courses\" TO m108_membership",
        "REVOKE UPDATE (\"Status\") ON courses.\"Courses\" FROM m108_membership",
        TestName = "Bootstrap_rejects_direct_course_update")]
    [TestCase("GRANT m108_archive TO m108_role_a WITH INHERIT TRUE, SET FALSE; GRANT m108_role_a TO m108_membership WITH INHERIT TRUE, SET FALSE",
        "REVOKE m108_role_a FROM m108_membership; REVOKE m108_archive FROM m108_role_a",
        TestName = "Bootstrap_rejects_transitively_inherited_course_update")]
    [TestCase("GRANT m108_archive TO m108_membership WITH INHERIT FALSE, SET TRUE",
        "REVOKE m108_archive FROM m108_membership",
        TestName = "Bootstrap_rejects_direct_set_role_course_update")]
    [TestCase("GRANT m108_archive TO m108_role_b WITH INHERIT TRUE, SET FALSE; GRANT m108_role_b TO m108_role_a WITH INHERIT FALSE, SET TRUE; GRANT m108_role_a TO m108_membership WITH INHERIT FALSE, SET TRUE",
        "REVOKE m108_role_a FROM m108_membership; REVOKE m108_role_b FROM m108_role_a; REVOKE m108_archive FROM m108_role_b",
        TestName = "Bootstrap_rejects_update_inherited_after_transitive_set_role")]
    [TestCase("GRANT m108_archive TO m108_membership WITH ADMIN TRUE, INHERIT FALSE, SET FALSE",
        "REVOKE m108_archive FROM m108_membership",
        TestName = "Bootstrap_rejects_direct_admin_option")]
    [TestCase("GRANT m108_archive TO m108_role_a WITH ADMIN TRUE, INHERIT FALSE, SET FALSE; GRANT m108_role_a TO m108_membership WITH INHERIT TRUE, SET FALSE",
        "REVOKE m108_role_a FROM m108_membership; REVOKE m108_archive FROM m108_role_a",
        TestName = "Bootstrap_rejects_inherited_admin_option")]
    [TestCase("GRANT m108_membership TO m108_outsider WITH INHERIT TRUE, SET FALSE",
        "REVOKE m108_membership FROM m108_outsider",
        TestName = "Bootstrap_rejects_direct_inheritance_of_membership_execute")]
    [TestCase("GRANT m108_membership TO m108_role_a WITH INHERIT FALSE, SET TRUE; GRANT m108_role_a TO m108_outsider WITH INHERIT FALSE, SET TRUE",
        "REVOKE m108_role_a FROM m108_outsider; REVOKE m108_membership FROM m108_role_a",
        TestName = "Bootstrap_rejects_transitive_set_role_to_membership")]
    [TestCase("GRANT m108_membership TO m108_outsider WITH ADMIN TRUE, INHERIT FALSE, SET FALSE",
        "REVOKE m108_membership FROM m108_outsider",
        TestName = "Bootstrap_rejects_membership_admin_only_grant")]
    [TestCase("GRANT SELECT (\"Name\") ON courses.\"Courses\" TO m108_lock_owner",
        "REVOKE SELECT (\"Name\") ON courses.\"Courses\" FROM m108_lock_owner",
        TestName = "Bootstrap_rejects_extra_owner_column_select")]
    [TestCase("GRANT UPDATE (\"Status\") ON courses.\"Courses\" TO m108_lock_owner",
        "REVOKE UPDATE (\"Status\") ON courses.\"Courses\" FROM m108_lock_owner",
        TestName = "Bootstrap_rejects_extra_owner_column_update")]
    [TestCase("GRANT SELECT (\"Id\") ON courses.\"Courses\" TO m108_lock_owner WITH GRANT OPTION",
        "REVOKE GRANT OPTION FOR SELECT (\"Id\") ON courses.\"Courses\" FROM m108_lock_owner",
        TestName = "Bootstrap_rejects_owner_column_grant_option")]
    [TestCase("GRANT EXECUTE ON FUNCTION courses.lock_course_for_enrollment(uuid) TO m108_membership WITH GRANT OPTION",
        "REVOKE GRANT OPTION FOR EXECUTE ON FUNCTION courses.lock_course_for_enrollment(uuid) FROM m108_membership",
        TestName = "Bootstrap_rejects_runtime_execute_grant_option")]
    public async Task Bootstrap_rejects_unsafe_privileges(string configure, string restore)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = deadline.Token;
        await ExecuteAsAdministratorAsync(configure, ct);
        try
        {
            var result = await database.ExecScriptAsync(bootstrapScript, ct);
            Assert.That(result.ExitCode, Is.Not.Zero);
            Assert.That(result.Stdout, Does.Contain("Invalid course lock owner or Membership runtime privileges."));
        }
        finally
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await ExecuteAsAdministratorAsync(restore, cleanup.Token);
        }
    }

    [Test]
    public async Task Courses_schema_owner_can_roll_back_and_reapply_after_function_ownership_transfer()
    {
        const string originalMigration = "20261103010833_AddCourses";
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = deadline.Token;
        var (member, context) = await NewEnrollmentAsync(ct);
        await using var courses = Courses(migrationConnection);
        var migrator = courses.GetService<IMigrator>();

        await migrator.MigrateAsync(originalMigration, ct);
        try
        {
            var store = new EfMembershipStore(runtime, audit, new Team21CourseEnrollmentLock());
            Assert.That(await store.AddAsync(member, context, ct), Is.EqualTo(AddMemberResult.Unavailable));
            Assert.That(await courses.Courses.AnyAsync(course => course.Id == member.CourseId, ct), Is.True);
            await AssertCountsAsync(member, context, 0, ct);
        }
        finally
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await migrator.MigrateAsync(cancellationToken: cleanup.Token);
            await BootstrapAsync(cleanup.Token);
        }
    }

    private static async Task<bool> CanExecuteAsync(string connectionString, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand("""
            SELECT pg_catalog.has_function_privilege('courses.lock_course_for_enrollment(uuid)', 'EXECUTE')
            """, connection);
        return await command.ExecuteScalarAsync(ct) is true;
    }

    private async Task ExecuteAsAdministratorAsync(string sql, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(ct);
    }

    private async Task BootstrapAsync(CancellationToken ct)
    {
        var result = await database.ExecScriptAsync(bootstrapScript, ct);
        Assert.That(result.ExitCode, Is.Zero, result.Stderr);
    }

    private string ConnectionFor(string role, string password) =>
        new NpgsqlConnectionStringBuilder(database.GetConnectionString())
        {
            Username = role, Password = password, Pooling = false
        }.ConnectionString;

    private static CoursesDbContext Courses(string connectionString)
    {
        var options = new DbContextOptionsBuilder<CoursesDbContext>();
        options.UseTeamNpgsql(connectionString, CoursesDbContext.SchemaName);
        return new CoursesDbContext(options.Options);
    }

    private async Task<(CourseMember Member, AuditContext Audit)> NewEnrollmentAsync(
        CancellationToken ct, bool missing = false, bool deleted = false)
    {
        var actor = Guid.NewGuid();
        var creation = Course.Create(Guid.NewGuid().ToString("N"), "Enrollment fixture", null, actor);
        Assert.That(creation.IsSuccess, Is.True, creation.Error?.Message);
        var course = creation.Value!;
        course.IsDeleted = deleted;
        if (!missing)
        {
            await using var db = Courses(database.GetConnectionString());
            db.Courses.Add(course);
            await db.SaveChangesAsync(ct);
        }

        var enrollment = CourseMember.Enroll(course.Id, Guid.NewGuid(), MemberRole.Student, actor, DateTimeOffset.UtcNow);
        Assert.That(enrollment.IsSuccess, Is.True);
        return (enrollment.Value!, new AuditContext(AuditActor.ForUser(actor), Guid.NewGuid().ToString("N")));
    }

    private static async Task<int> ArchiveAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, CourseMember member, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("""
            UPDATE courses."Courses"
            SET "Status" = 'Archived', "ArchivedAt" = pg_catalog.now(), "ArchivedBy" = @actor
            WHERE "Id" = @course
            """, connection, transaction);
        command.Parameters.AddWithValue("actor", member.EnrolledBy);
        command.Parameters.AddWithValue("course", member.CourseId);
        return await command.ExecuteNonQueryAsync(ct);
    }

    private static async Task AssertBlockedAsync(NpgsqlTransaction holder, int waiterPid, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("""
            SELECT pg_catalog.pg_backend_pid() = ANY(pg_catalog.pg_blocking_pids(@waiter))
            """, holder.Connection, holder);
        command.Parameters.AddWithValue("waiter", waiterPid);
        while (await command.ExecuteScalarAsync(ct) is not true)
            await Task.Delay(25, ct);
    }

    private async Task AssertCountsAsync(CourseMember member, AuditContext context, int expected, CancellationToken ct)
    {
        await using var db = new MembershipContexts(database.GetConnectionString()).CreateDbContext();
        Assert.That(await db.CourseMembers.CountAsync(row => row.CourseId == member.CourseId, ct), Is.EqualTo(expected));
        await using var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand("""
            SELECT count(*) FROM audit.audit_events WHERE correlation_id = @correlation
            """, connection);
        command.Parameters.AddWithValue("correlation", context.CorrelationId);
        Assert.That(await command.ExecuteScalarAsync(ct), Is.EqualTo((long)expected));
    }

    private sealed class MembershipContexts(string connectionString) : IDbContextFactory<MembershipDbContext>
    {
        public MembershipDbContext CreateDbContext() =>
            new(new DbContextOptionsBuilder<MembershipDbContext>()
                .UseNpgsql(connectionString, npgsql =>
                    npgsql.MigrationsHistoryTable("__EFMigrationsHistory", MembershipDbContext.Schema)).Options);
    }

    private sealed class ObservedLock : ICourseEnrollmentLock
    {
        private readonly Team21CourseEnrollmentLock inner = new();
        public TaskCompletionSource<int> Pid { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ValueTask<CourseEnrollmentLockResult> LockForEnrollmentAsync(
            Guid courseId, DbTransaction transaction, CancellationToken cancellationToken = default)
        {
            if (transaction.Connection is NpgsqlConnection connection)
                Pid.TrySetResult(connection.ProcessID);

            return inner.LockForEnrollmentAsync(courseId, transaction, cancellationToken);
        }
    }

    private sealed class GatedAudit(ITransactionalAuditWriter writer, bool reject) : ITransactionalAuditWriter
    {
        public TaskCompletionSource<NpgsqlTransaction> Transaction { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Finish { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async ValueTask<AuditWriteResult> WriteAsync(AuditEventDraft draft, AuditContext context,
            DbTransaction transaction, CancellationToken cancellationToken = default)
        {
            var result = await writer.WriteAsync(draft, context, transaction, cancellationToken);
            if (result.IsRecorded && transaction is NpgsqlTransaction pg)
                Transaction.TrySetResult(pg);

            await Finish.Task.WaitAsync(cancellationToken);
            return reject ? AuditWriteResult.Unavailable() : result;
        }
    }
}
