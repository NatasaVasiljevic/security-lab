using Microsoft.Extensions.Logging.Abstractions;
using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using Team21.Acc.Api.Groups;
using Team21.Acc.Core.Common;
using Team21.Acc.Core.Groups;
using Team21.Acc.Core.Groups.Dtos;
using Team21.Acc.Core.Groups.Visibility;
using Team21.Acc.Core.Groups.Visibility.Interfaces;
using Team21.Acc.Core.Interfaces;
using Team21.Acc.Infrastructure.Common;
using Team21.Acc.Infrastructure.Groups.Data;
using Team21.Acc.Infrastructure.Groups.Services;

namespace Team21.Acc.Tests.Groups;

/// <summary>
/// ACC-06 group persistence on a real PostgreSQL server through Npgsql (M2-02): the AddGroups
/// migration, filtered unique indexes, concurrent add and remove, soft delete and re-add.
/// <para>
/// Opt-in like <c>CoursePostgreSqlTests</c>: TEAM21_ACC_TEST_POSTGRES must point to an explicitly
/// disposable test PostgreSQL server whose account has CREATEDB, never to an application, shared or
/// production server. Every test creates its own database with a generated name, applies the real
/// migrations and drops only the databases it recorded as created. The database named in the
/// connection string is only used to issue CREATE/DROP DATABASE and is never dropped.
/// </para>
/// <para>
/// Account status, course membership, course state and audit are doubles of the other modules'
/// readers. These tests prove ACC-06 persistence on PostgreSQL, not central IDN, membership or AUD.
/// </para>
/// </summary>
[Category("PostgreSql")]
public class GroupPostgreSqlTests
{
    private const string ActiveMemberIndex = "IX_GroupMembers_GroupId_UserId";
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(30);

    private DisposableGroupsDatabases _databases = null!;

    private Guid _courseId;
    private Guid _teacher;
    private Guid _otherTeacher;
    private Guid _student;
    private AccountStatuses _accounts = null!;
    private CourseMemberships _courseMembers = null!;
    private CourseStates _courseStates = null!;
    // Denials only; successful mutations go to the central transactional Audit double (BL-SH-01)
    private RecordingAuditTrail _audit = null!;
    private RecordingGroupMutationAudit _mutations = null!;
    private RecordingGroupDenialAudit _denials = null!;

    [SetUp]
    public void ValidWorld()
    {
        if (DisposableGroupsDatabases.ServerConnectionString is not { } server)
        {
            Assert.Ignore($"Set {DisposableGroupsDatabases.ConnectionVariable} to a dedicated PostgreSQL test server.");
            return;
        }

        _databases = new DisposableGroupsDatabases(server);
        _courseId = Guid.NewGuid();
        _teacher = Guid.NewGuid();
        _otherTeacher = Guid.NewGuid();
        _student = Guid.NewGuid();
        _accounts = new AccountStatuses();
        _courseMembers = new CourseMemberships();
        _courseStates = new CourseStates();
        _audit = new RecordingAuditTrail();
        _mutations = new RecordingGroupMutationAudit();
        _denials = new RecordingGroupDenialAudit();

        _courseStates.Set(_courseId, CourseState.Active);
        GivenMember(_teacher, CourseRole.Teacher);
        GivenMember(_otherTeacher, CourseRole.Teacher);
        GivenMember(_student, CourseRole.Student);
    }

    [TearDown]
    public async Task DropCreatedDatabases()
    {
        // Only the databases this test created (see DisposableGroupsDatabases)
        if (_databases is not null)
            await _databases.DisposeAsync();
    }

    // PG-A. Spec ACC-06, OPS-01, OPS-05, 8.2 (migrations). The AddGroups migration builds the whole
    // groups schema on an empty database, and M2-01's concurrency token needs no schema change.
    // Also covers the existing xmin convention: Version is the system column, not a user column.
    [Test]
    public async Task Migration_EmptyDatabase_CreatesGroupsSchemaKeysAndFilteredUniqueIndexes()
    {
        var options = await CreateDatabaseAsync(migrate: false);
        await using (var empty = NewDb(options))
        {
            Assert.That(await empty.Database.GetAppliedMigrationsAsync(), Is.Empty, "precondition: empty database");
            await empty.Database.MigrateAsync();

            Assert.That(await empty.Database.GetAppliedMigrationsAsync(), Is.EqualTo(empty.Database.GetMigrations()));
            Assert.That(await empty.Database.GetPendingMigrationsAsync(), Is.Empty);
            Assert.That(empty.Database.HasPendingModelChanges(), Is.False);
        }

        var connection = ConnectionStringOf(options);
        Assert.That(await QueryAsync(connection,
                "SELECT table_name FROM information_schema.tables WHERE table_schema = 'groups' ORDER BY table_name"),
            Is.EqualTo(new[] { "GroupMaterialAccess", "GroupMembers", "Groups", "MaterialAudiences", "__EFMigrationsHistory" }));

        Assert.That(await QueryAsync(connection,
                "SELECT c.conname FROM pg_constraint c JOIN pg_namespace n ON n.oid = c.connamespace " +
                "WHERE n.nspname = 'groups' AND c.contype = 'f' ORDER BY c.conname"),
            Is.EqualTo(new[]
            {
                "FK_GroupMaterialAccess_Groups_GroupId",
                "FK_GroupMaterialAccess_MaterialAudiences_MaterialAudienceId",
                "FK_GroupMembers_Groups_GroupId"
            }));

        var filteredUnique = new Dictionary<string, string>
        {
            [ActiveMemberIndex] = "\"IsDeleted\" = false",
            ["IX_GroupMaterialAccess_MaterialAudienceId_GroupId"] = "\"IsDeleted\" = false",
            ["IX_MaterialAudiences_MaterialType_MaterialId"] = "\"IsDeleted\" = false",
            ["IX_Groups_CourseId_Name"] = "'Active'"
        };
        foreach (var (index, predicate) in filteredUnique)
        {
            var definition = await QueryAsync(connection,
                "SELECT indexdef FROM pg_indexes WHERE schemaname = 'groups' AND indexname = @name", index);
            Assert.That(definition, Has.Count.EqualTo(1), index);
            Assert.That(definition[0], Does.StartWith("CREATE UNIQUE INDEX").And.Contain(" WHERE ").And.Contain(predicate), index);
        }

        Assert.That(await QueryAsync(connection,
                "SELECT table_name FROM information_schema.columns WHERE table_schema = 'groups' AND column_name = 'xmin'"),
            Is.Empty, "xmin is PostgreSQL's system column, never created as a user column");
        await using var db = NewDb(options);
        var group = new Group { CourseId = _courseId, Name = "xmin check", CreatedBy = _teacher };
        db.Groups.Add(group);
        await db.SaveChangesAsync();
        Assert.That(group.Version, Is.Not.Zero, "Version is read back from xmin on insert");
    }

    // PG-B. Spec ACC-06, SEC-01, OPS-02. Two teachers add the same student to the same group at once.
    // Both requests pass the service's duplicate check and meet at SaveChanges before either inserts,
    // so only the partial unique index can stop the second one.
    [Test]
    public async Task AddMember_ConcurrentDuplicate_OneSucceedsOtherReturnsConflict()
    {
        var options = await CreateDatabaseAsync();
        var group = await SeedGroupAsync(options);
        var barrier = new SaveBarrier(parties: 2, Bound);

        async Task<Result<GroupMemberDto>> AddAs(Guid teacher)
        {
            await using var db = NewDb(options, barrier);
            return await CreateService(teacher, db).AddMemberAsync(_courseId, group.Id, _student);
        }

        var results = await Task.WhenAll(
            Task.Run(() => AddAs(_teacher)),
            Task.Run(() => AddAs(_otherTeacher))).WaitAsync(Bound);

        Assert.That(barrier.Arrived, Is.EqualTo(2), "both requests reached the persistence boundary");
        Assert.That(results.Count(r => r.IsSuccess), Is.EqualTo(1));
        var loser = results.Single(r => !r.IsSuccess);
        Assert.That(loser.Error!.Type, Is.EqualTo(ErrorType.Conflict));
        Assert.That(loser.Error.Message, Is.EqualTo("Student is already a member of this group."));

        var stored = await AllMembersAsync(options);
        Assert.That(stored, Has.Count.EqualTo(1), "the losing insert left no row");
        Assert.That(stored[0].IsDeleted, Is.False);
        Assert.That(stored[0].Id, Is.EqualTo(results.Single(r => r.IsSuccess).Value!.Id));
        // Exactly one success, recorded in the winner's transaction (BL-SH-01); the loser records nothing
        var winner = results.Single(r => r.IsSuccess).Value!;
        Assert.That(_mutations.Records, Has.Length.EqualTo(1));
        Assert.That(_mutations.Records[0] with { Actor = Guid.Empty }, Is.EqualTo(new GroupMutationRecord(
            RecordingGroupMutationAudit.MemberAdded, Guid.Empty, _courseId, group.Id, _student)));
        Assert.That(_mutations.Records[0].Actor, Is.AnyOf(_teacher, _otherTeacher));
        Assert.That(winner.UserId, Is.EqualTo(_student));
        Assert.That(_audit.Snapshot(), Is.Empty);
    }

    // PG-C. Spec ACC-06, 2.1 (history kept), OPS-02. The winner's UPDATE holds the row lock in its own
    // open READ COMMITTED transaction: since BL-SH-01 GroupService owns that transaction, so the winner is
    // held after its Audit record and before its commit (the Audit double waits there). The loser's
    // UPDATE ... WHERE "IsDeleted" = false is seen waiting on that lock in pg_stat_activity. After the
    // commit PostgreSQL re-checks the WHERE, finds no active row and the loser gets NotFound, without an
    // Audit record. This is real lock contention, not only a stale update.
    [Test]
    public async Task RemoveMember_LoserWaitsOnWinnersRowLock_ReturnsNotFoundAndKeepsWinnersHistory()
    {
        var options = await CreateDatabaseAsync();
        var group = await SeedGroupAsync(options);
        var seeded = await SeedMemberAsync(options, group.Id, _student);

        // The winner records its Audit inside its transaction and then waits here, holding the row lock
        using var winnerHoldsLock = new ManualResetEventSlim();
        using var releaseWinner = new ManualResetEventSlim();
        _mutations.AfterRecord = () =>
        {
            winnerHoldsLock.Set();
            releaseWinner.Wait(Bound);
        };
        var winnerTask = Task.Run(async () =>
        {
            await using var winnerDb = NewDb(options);
            return await CreateService(_teacher, winnerDb).RemoveMemberAsync(_courseId, group.Id, _student);
        });
        Task<Result>? loserTask = null;
        try
        {
            Assert.That(winnerHoldsLock.Wait(Bound), Is.True, "precondition: the winner saved and recorded, not committed yet");
            loserTask = Task.Run(async () =>
            {
                await using var loserDb = NewDb(options);
                return await CreateService(_otherTeacher, loserDb).RemoveMemberAsync(_courseId, group.Id, _student);
            });

            await WaitForLockWaitAsync(options, loserTask);
        }
        finally
        {
            // The winner always continues, so no request outlives the test into TearDown
            releaseWinner.Set();
            await Task.WhenAny(winnerTask, Task.Delay(Bound));
            if (loserTask is not null)
                await Task.WhenAny(loserTask, Task.Delay(Bound));
        }

        var winner = await winnerTask.WaitAsync(Bound);
        Assert.That(winner.IsSuccess, Is.True, "the winner committed after the loser started waiting");
        var loser = await loserTask.WaitAsync(Bound);
        GroupMember winnersRow;
        await using (var read = NewDb(options))
            winnersRow = await read.GroupMembers
                .IgnoreQueryFilters([TeamDbContextBase.SoftDeleteFilter])
                .AsNoTracking()
                .SingleAsync(m => m.Id == seeded.Id);

        Assert.That(loser.IsSuccess, Is.False);
        Assert.That(loser.Error!.Type, Is.EqualTo(ErrorType.NotFound));
        Assert.That(loser.Error.Message, Is.EqualTo("Group member not found."));

        var stored = await AllMembersAsync(options);
        Assert.That(stored, Has.Count.EqualTo(1), "one historical row, nothing added");
        Assert.Multiple(() =>
        {
            Assert.That(stored[0].Id, Is.EqualTo(seeded.Id));
            Assert.That(stored[0].IsDeleted, Is.True);
            Assert.That(stored[0].DeletedBy, Is.EqualTo(_teacher), "the winner's history is kept");
            Assert.That(stored[0].UpdatedBy, Is.EqualTo(_teacher));
            Assert.That(stored[0].DeletedAt, Is.EqualTo(winnersRow.DeletedAt));
            Assert.That(stored[0].UpdatedAt, Is.EqualTo(winnersRow.UpdatedAt));
        });
        Assert.That(await ActiveMemberCountAsync(options, group.Id), Is.Zero);
        Assert.That(_mutations.Records, Is.EqualTo(new[]
        {
            new GroupMutationRecord(RecordingGroupMutationAudit.MemberRemoved, _teacher, _courseId, group.Id, _student)
        }), "only the winner's removal is recorded");
        Assert.That(_audit.Snapshot(), Is.Empty);
    }

    // PG-D. Spec ACC-06 (members of one group do not see closed materials of another), 2.1, SEC-01.
    // Removal hides the membership from normal reads and from the real GroupMembershipReader, keeps
    // the row as history, and the real visibility path then denies the restricted material.
    [Test]
    public async Task RemoveMember_SoftDeletedRowIsHistoryOnlyAndRestrictedMaterialIsDenied()
    {
        var options = await CreateDatabaseAsync();
        var group = await SeedGroupAsync(options);
        await SeedMemberAsync(options, group.Id, _student);
        var material = await SeedRestrictedMaterialAsync(options, group.Id);
        var denials = new RecordingVisibilityAudit();

        var before = await CanStudentReadAsync(options, material, denials);
        Assert.That(before.IsSuccess, Is.True, "precondition: the group member sees the material");

        await using (var db = NewDb(options))
        {
            var removal = await CreateService(_teacher, db).RemoveMemberAsync(_courseId, group.Id, _student);
            Assert.That(removal.IsSuccess, Is.True);
        }

        Assert.That(await ActiveMemberCountAsync(options, group.Id), Is.Zero, "the query filter hides the removed row");
        var history = await AllMembersAsync(options);
        Assert.That(history, Has.Count.EqualTo(1));
        Assert.That((history[0].IsDeleted, history[0].DeletedBy), Is.EqualTo((true, (Guid?)_teacher)));

        await using (var db = NewDb(options))
            Assert.That(await new GroupMembershipReader(db).GroupsOfAsync(_student, _courseId), Is.Empty);

        var after = await CanStudentReadAsync(options, material, denials);
        Assert.That(after.IsSuccess, Is.False);
        Assert.That(after.Error!.Type, Is.EqualTo(ErrorType.NotFound));
        Assert.That(after.Error.Message, Is.EqualTo("Material not found."));
        Assert.That(denials.Snapshot().Select(d => (d.ActorId, d.Reason)),
            Is.EqualTo(new[] { ((Guid?)_student, DenialReason.NotInGroup) }));
    }

    // PG-E. Spec ACC-06, 2.1 (history kept). Re-adding after removal makes a new row, the old row is
    // untouched, and the partial unique index allows deleted history but never two active rows.
    [Test]
    public async Task ReAddAfterRemoval_KeepsDeletedRowAndIndexAllowsOnlyOneActiveRow()
    {
        var options = await CreateDatabaseAsync();
        var group = await SeedGroupAsync(options);

        await using (var db = NewDb(options))
            Assert.That((await CreateService(_teacher, db).AddMemberAsync(_courseId, group.Id, _student)).IsSuccess, Is.True);
        await using (var db = NewDb(options))
            Assert.That((await CreateService(_teacher, db).RemoveMemberAsync(_courseId, group.Id, _student)).IsSuccess, Is.True);
        var removedRow = (await AllMembersAsync(options)).Single();

        Guid newId;
        await using (var db = NewDb(options))
        {
            var readd = await CreateService(_otherTeacher, db).AddMemberAsync(_courseId, group.Id, _student);
            Assert.That(readd.IsSuccess, Is.True);
            newId = readd.Value!.Id;
        }

        var stored = await AllMembersAsync(options);
        Assert.That(stored, Has.Count.EqualTo(2));
        var oldRow = stored.Single(m => m.Id == removedRow.Id);
        var newRow = stored.Single(m => m.Id == newId);
        Assert.Multiple(() =>
        {
            Assert.That(newId, Is.Not.EqualTo(removedRow.Id));
            Assert.That(oldRow.IsDeleted, Is.True);
            Assert.That(oldRow.CreatedAt, Is.EqualTo(removedRow.CreatedAt));
            Assert.That(oldRow.CreatedBy, Is.EqualTo(removedRow.CreatedBy));
            Assert.That(oldRow.DeletedAt, Is.EqualTo(removedRow.DeletedAt));
            Assert.That(oldRow.DeletedBy, Is.EqualTo(removedRow.DeletedBy));
            Assert.That(oldRow.UpdatedAt, Is.EqualTo(removedRow.UpdatedAt));
            Assert.That(newRow.IsDeleted, Is.False);
            Assert.That(newRow.CreatedBy, Is.EqualTo(_otherTeacher));
        });

        // Straight to the table, past the service check: only the index can refuse it
        await using var raw = NewDb(options);
        raw.GroupMembers.Add(new GroupMember { GroupId = group.Id, UserId = _student, CreatedBy = _teacher });
        var error = Assert.ThrowsAsync<DbUpdateException>(async () => await raw.SaveChangesAsync());
        var postgres = error!.InnerException as PostgresException;
        Assert.That(postgres?.SqlState, Is.EqualTo(PostgresErrorCodes.UniqueViolation));
        Assert.That(postgres!.ConstraintName, Is.EqualTo(ActiveMemberIndex));
        Assert.That(await ActiveMemberCountAsync(options, group.Id), Is.EqualTo(1));
    }

    // PG-F. ASN-05 / ACC-06 (M2-03). ASN's IGroupMembership answered by the ACC-06 adapter over the real
    // reader: an active membership counts; after removal the next check is false; memberships in an
    // archived group or a soft deleted group never count.
    [Test]
    public async Task AssignmentAdapter_RealReader_DeniesRemovedMemberAndArchivedOrDeletedGroups()
    {
        var options = await CreateDatabaseAsync();
        var active = await SeedGroupAsync(options);
        var archived = await SeedGroupAsync(options, "Archived group");
        var deleted = await SeedGroupAsync(options, "Deleted group");
        foreach (var group in new[] { active, archived, deleted })
            await SeedMemberAsync(options, group.Id, _student);

        await using (var db = NewDb(options))
        {
            var archive = await db.Groups.SingleAsync(g => g.Id == archived.Id);
            archive.Status = GroupStatus.Archived;
            archive.ArchivedAt = DateTime.UtcNow;
            archive.ArchivedBy = _teacher;
            var delete = await db.Groups.SingleAsync(g => g.Id == deleted.Id);
            delete.IsDeleted = true;
            delete.DeletedAt = DateTime.UtcNow;
            delete.DeletedBy = _teacher;
            await db.SaveChangesAsync();
        }

        var inActive = await IsAssignmentGroupMemberAsync(options, active.Id);
        var inArchived = await IsAssignmentGroupMemberAsync(options, archived.Id);
        var inDeleted = await IsAssignmentGroupMemberAsync(options, deleted.Id);
        Assert.Multiple(() =>
        {
            Assert.That(inActive, Is.True, "active group");
            Assert.That(inArchived, Is.False, "archived group");
            Assert.That(inDeleted, Is.False, "deleted group");
        });

        await using (var db = NewDb(options))
            Assert.That((await CreateService(_teacher, db).RemoveMemberAsync(_courseId, active.Id, _student)).IsSuccess, Is.True);

        Assert.That(await IsAssignmentGroupMemberAsync(options, active.Id), Is.False, "next check after removal");
    }

    private async Task<bool> IsAssignmentGroupMemberAsync(DbContextOptions<GroupsDbContext> options, Guid groupId)
    {
        await using var db = NewDb(options);
        return await new AssignmentGroupMembershipAdapter(new GroupMembershipReader(db))
            .IsGroupMemberAsync(_student.ToString("D"), _courseId.ToString("D"), groupId.ToString("D"));
    }

    // Database lifecycle

    private Task<DbContextOptions<GroupsDbContext>> CreateDatabaseAsync(bool migrate = true) =>
        _databases.CreateAsync(migrate);

    private static string ConnectionStringOf(DbContextOptions<GroupsDbContext> options)
    {
        using var db = new GroupsDbContext(options);
        return db.Database.GetConnectionString()!;
    }

    // Catalog reads; the optional value is bound as @name, never put into the SQL text
    private static async Task<List<string>> QueryAsync(string connectionString, string sql, string? name = null)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        if (name is not null)
            command.Parameters.AddWithValue("name", name);
        await using var reader = await command.ExecuteReaderAsync();
        var values = new List<string>();
        while (await reader.ReadAsync())
            values.Add(reader.GetString(0));
        return values;
    }

    // Bounded wait until a backend of this test's database waits on a lock, i.e. the loser's UPDATE
    private static async Task WaitForLockWaitAsync(DbContextOptions<GroupsDbContext> options, Task loserTask)
    {
        var connectionString = ConnectionStringOf(options);
        var database = new NpgsqlConnectionStringBuilder(connectionString).Database!;
        var deadline = DateTime.UtcNow + Bound;

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT count(*) FROM pg_stat_activity WHERE datname = @db AND wait_event_type = 'Lock' " +
            "AND query LIKE '%GroupMembers%'", connection);
        command.Parameters.AddWithValue("db", database);

        while (true)
        {
            if (loserTask.IsCompleted)
                Assert.Fail("The losing removal finished without waiting on the winner's row lock.");

            if ((long)(await command.ExecuteScalarAsync())! > 0)
                return;

            if (DateTime.UtcNow > deadline)
                Assert.Fail("The losing removal never waited on the winner's row lock.");

            await Task.Delay(25);
        }
    }

    // Data helpers, each in its own context like a separate request

    private static GroupsDbContext NewDb(DbContextOptions<GroupsDbContext> options, IInterceptor? interceptor = null) =>
        interceptor is null
            ? new GroupsDbContext(options)
            : new GroupsDbContext(new DbContextOptionsBuilder<GroupsDbContext>(options).AddInterceptors(interceptor).Options);

    private GroupService CreateService(Guid callerId, GroupsDbContext db) =>
        new(db, new StubCurrentActor(callerId), _courseMembers, _accounts, _courseStates, _mutations, _denials, _audit, new TestCorrelationContext(), NullLogger<GroupService>.Instance);

    private void GivenMember(Guid userId, CourseRole role)
    {
        _accounts.Set(userId, AccountStatus.Active);
        _courseMembers.Set(userId, new CourseMembership(_courseId, role, Active: true, CanReview: role == CourseRole.Teacher));
    }

    private async Task<Group> SeedGroupAsync(DbContextOptions<GroupsDbContext> options, string name = "Group A")
    {
        await using var db = NewDb(options);
        var group = new Group { CourseId = _courseId, Name = name, CreatedBy = _teacher };
        db.Groups.Add(group);
        await db.SaveChangesAsync();
        return group;
    }

    private async Task<GroupMember> SeedMemberAsync(DbContextOptions<GroupsDbContext> options, Guid groupId, Guid userId)
    {
        await using var db = NewDb(options);
        var member = new GroupMember { GroupId = groupId, UserId = userId, CreatedBy = _teacher };
        db.GroupMembers.Add(member);
        await db.SaveChangesAsync();
        return member;
    }

    private async Task<MaterialRef> SeedRestrictedMaterialAsync(DbContextOptions<GroupsDbContext> options, Guid groupId)
    {
        await using var db = NewDb(options);
        var audience = new MaterialAudience
        {
            CourseId = _courseId,
            MaterialType = MaterialType.Assignment,
            MaterialId = Guid.NewGuid(),
            Visibility = MaterialVisibility.RestrictedToGroups,
            CreatedBy = _teacher
        };
        audience.GroupAccess.Add(new GroupMaterialAccess { GroupId = groupId, CreatedBy = _teacher });
        db.MaterialAudiences.Add(audience);
        await db.SaveChangesAsync();
        return new MaterialRef(audience.MaterialType, audience.MaterialId);
    }

    private async Task<Result> CanStudentReadAsync(
        DbContextOptions<GroupsDbContext> options, MaterialRef material, RecordingVisibilityAudit denials)
    {
        await using var db = NewDb(options);
        var visibility = new MaterialVisibilityService(
            new StubCurrentActor(_student),
            new FixedCorrelation(),
            _accounts,
            _courseMembers,
            _courseStates,
            new MaterialAccessRuleReader(db),
            new GroupMembershipReader(db),
            denials,
            TimeProvider.System,
            NullLogger<MaterialVisibilityService>.Instance);
        return await visibility.CanAccessAsync(material, MaterialAction.Read);
    }

    private static async Task<List<GroupMember>> AllMembersAsync(DbContextOptions<GroupsDbContext> options)
    {
        await using var db = NewDb(options);
        return await db.GroupMembers
            .IgnoreQueryFilters([TeamDbContextBase.SoftDeleteFilter])
            .AsNoTracking()
            .ToListAsync();
    }

    private static async Task<int> ActiveMemberCountAsync(DbContextOptions<GroupsDbContext> options, Guid groupId)
    {
        await using var db = NewDb(options);
        return await db.GroupMembers.CountAsync(m => m.GroupId == groupId);
    }

    // Holds every request at SaveChanges until all parties arrived, so all of them passed their checks
    private sealed class SaveBarrier(int parties, TimeSpan bound) : SaveChangesInterceptor
    {
        private readonly TaskCompletionSource _allArrived = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _arrived;

        public int Arrived => Volatile.Read(ref _arrived);

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref _arrived) == parties)
                _allArrived.TrySetResult();

            await _allArrived.Task.WaitAsync(bound, cancellationToken);
            return result;
        }
    }

    // Test doubles; the audit doubles are called from parallel requests, so they lock

    private sealed record AuditRecord(string Action, Guid ResourceId, AuditOutcome Outcome);

    private sealed class RecordingAuditTrail : IAuditTrail
    {
        private readonly List<AuditRecord> _records = [];
        private readonly Lock _gate = new();

        public AuditRecord[] Snapshot()
        {
            lock (_gate)
                return [.. _records];
        }

        public Task RecordAsync(string action, Guid resourceId, AuditOutcome outcome, CancellationToken ct = default)
        {
            lock (_gate)
                _records.Add(new AuditRecord(action, resourceId, outcome));
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingVisibilityAudit : IVisibilityAuditWriter
    {
        private readonly List<VisibilityDenial> _denials = [];
        private readonly Lock _gate = new();

        public VisibilityDenial[] Snapshot()
        {
            lock (_gate)
                return [.. _denials];
        }

        public Task WriteDenialAsync(VisibilityDenial denial, CancellationToken ct = default)
        {
            lock (_gate)
                _denials.Add(denial);
            return Task.CompletedTask;
        }
    }

    private sealed class FixedCorrelation : ICorrelationContext
    {
        public string CorrelationId => "m2-02-test";
    }

    private sealed class StubCurrentActor(Guid? userId) : ICurrentActor
    {
        public Guid? UserId { get; } = userId;
        public bool IsAuthenticated => UserId is not null;
    }

    // Unknown accounts are inactive, like the deny-all default. Written in SetUp only, then read.
    private sealed class AccountStatuses : IAccountStatusReader
    {
        private readonly Dictionary<Guid, AccountStatus> _statuses = new();

        public void Set(Guid accountId, AccountStatus status) => _statuses[accountId] = status;

        public Task<AccountStatus> GetStatusAsync(Guid accountId, CancellationToken ct = default) =>
            Task.FromResult(_statuses.GetValueOrDefault(accountId, AccountStatus.Inactive));
    }

    // Honest double: a membership is only ever returned for its own course
    private sealed class CourseMemberships : ICourseMembershipReader
    {
        private readonly Dictionary<(Guid, Guid), CourseMembership> _memberships = new();

        public void Set(Guid accountId, CourseMembership membership) =>
            _memberships[(accountId, membership.CourseId)] = membership;

        public Task<CourseMembership?> FindAsync(Guid accountId, Guid courseId, CancellationToken ct = default) =>
            Task.FromResult(_memberships.GetValueOrDefault((accountId, courseId)));
    }

    private sealed class CourseStates : ICourseStateReader
    {
        private readonly Dictionary<Guid, CourseState> _states = new();

        public void Set(Guid courseId, CourseState state) => _states[courseId] = state;

        public Task<CourseState?> GetStateAsync(Guid courseId, CancellationToken ct = default) =>
            Task.FromResult(_states.TryGetValue(courseId, out var state) ? state : (CourseState?)null);
    }
}
