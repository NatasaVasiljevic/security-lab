using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Team21.Acc.Core.Common;
using Team21.Acc.Core.Groups.Interfaces;
using Team21.Acc.Infrastructure.Groups.Data;

namespace Team21.Acc.Tests.Groups;

/// <summary>
/// BL-SH-01: a groups database on SQLite in memory for GroupService tests whose mutations need a real
/// relational transaction (EF in memory has none). A named shared-cache database, kept alive by one open
/// connection for the fixture's lifetime, so every context opens its own connection to the same data,
/// as separate requests would. SQLite enforces the unique and filtered indexes and the concurrency token,
/// but it is not PostgreSQL: provider error classification, locking and Audit atomicity are proven in the
/// PostgreSql fixtures.
/// </summary>
internal sealed class SqliteGroupsDatabase : IDisposable
{
    private readonly SqliteConnection _keepAlive;

    public SqliteGroupsDatabase()
    {
        var connectionString = $"Data Source=t21-groups-{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
        _keepAlive = new SqliteConnection(connectionString);
        _keepAlive.Open();
        Options = new DbContextOptionsBuilder<GroupsDbContext>().UseSqlite(connectionString).Options;

        // The production model, created from its own script. Only difference: PostgreSQL generates the
        // row version (xmin) of groups and audiences itself; SQLite does not, so the column gets a default.
        using var db = new GroupsDbContext(Options);
        var script = db.Database.GenerateCreateScript();
        var adapted = script.Replace("\"Version\" INTEGER NOT NULL", "\"Version\" INTEGER NOT NULL DEFAULT 0");
        if (adapted == script)
            Assert.Fail("The groups model no longer has the expected row version column.");
        db.Database.ExecuteSqlRaw(adapted);
    }

    public DbContextOptions<GroupsDbContext> Options { get; }

    public void Dispose() => _keepAlive.Dispose();
}

/// <summary>One successful mutation record as the central adapter would write it.</summary>
public sealed record GroupMutationRecord(string Event, Guid Actor, Guid Course, Guid Group, Guid? Member);

/// <summary>One confirmed group denial as handed to the central adapter.</summary>
public sealed record GroupDenialRecord(GroupDenialAction Action, Guid? VerifiedCourseId);

/// <summary>
/// Test double of Member 1's central <see cref="IGroupDenialAudit"/> (the real adapter is Acc06DenialAudit
/// in Platform.Api). Every call is recorded; the answer is Success unless a failure Result is configured,
/// as the adapter reports a lost record (it never throws).
/// </summary>
internal sealed class RecordingGroupDenialAudit : IGroupDenialAudit
{
    private readonly Lock _gate = new();
    private readonly List<GroupDenialRecord> _records = [];

    public GroupDenialRecord[] Records { get { lock (_gate) return [.. _records]; } }

    /// <summary>The answer of the next calls; Success when null.</summary>
    public Func<Result>? Answer { get; set; }

    public ValueTask<Result> RecordConfirmedDenialAfterAccessAllowAsync(
        GroupDenialAction action, Guid? verifiedCourseId = null)
    {
        lock (_gate)
            _records.Add(new GroupDenialRecord(action, verifiedCourseId));
        return ValueTask.FromResult(Answer?.Invoke() ?? Result.Success());
    }
}

/// <summary>
/// Test double of Member 1's central <see cref="IGroupMutationAudit"/> (the real adapter is
/// TransactionalGroupAudit in Platform.Api). It answers like the adapter: Success records the event,
/// a configured failure records nothing. It also checks that a real, open transaction was handed over.
/// </summary>
internal sealed class RecordingGroupMutationAudit : IGroupMutationAudit
{
    public const string GroupCreated = "course.group.created";
    public const string MemberAdded = "course.group.member.added";
    public const string MemberRemoved = "course.group.member.removed";

    private readonly Lock _gate = new();
    private readonly List<GroupMutationRecord> _records = [];
    private readonly List<DbTransaction> _transactions = [];
    private int _calls;

    // Thread safe: PostgreSQL race tests run two requests at the same time
    public GroupMutationRecord[] Records { get { lock (_gate) return [.. _records]; } }
    public DbTransaction[] Transactions { get { lock (_gate) return [.. _transactions]; } }
    public int Calls => Volatile.Read(ref _calls);

    /// <summary>The answer of the next calls; Success when null.</summary>
    public Func<Result>? Answer { get; set; }

    /// <summary>An exception the next calls raise instead of answering, as a failing dependency would.</summary>
    public Func<Exception>? Failure { get; set; }

    /// <summary>Runs after a successful record, inside the caller's transaction (for example to cancel).</summary>
    public Action? AfterRecord { get; set; }

    public ValueTask<Result> RecordGroupCreatedAsync(
        Guid actorId, Guid courseId, Guid groupId, DbTransaction transaction, CancellationToken ct = default) =>
        Record(GroupCreated, actorId, courseId, groupId, null, transaction, ct);

    public ValueTask<Result> RecordMemberAddedAsync(
        Guid actorId, Guid courseId, Guid groupId, Guid memberAccountId, DbTransaction transaction, CancellationToken ct = default) =>
        Record(MemberAdded, actorId, courseId, groupId, memberAccountId, transaction, ct);

    public ValueTask<Result> RecordMemberRemovedAsync(
        Guid actorId, Guid courseId, Guid groupId, Guid memberAccountId, DbTransaction transaction, CancellationToken ct = default) =>
        Record(MemberRemoved, actorId, courseId, groupId, memberAccountId, transaction, ct);

    private ValueTask<Result> Record(
        string eventType, Guid actorId, Guid courseId, Guid groupId, Guid? memberAccountId,
        DbTransaction transaction, CancellationToken ct)
    {
        Interlocked.Increment(ref _calls);
        if (ct.IsCancellationRequested)
            return ValueTask.FromCanceled<Result>(ct);

        Assert.That(transaction, Is.Not.Null, "the caller hands over its transaction");
        Assert.That(transaction.Connection, Is.Not.Null, "the transaction is still open when Audit records");

        if (Failure is { } failure)
            return ValueTask.FromException<Result>(failure());

        var answer = Answer?.Invoke() ?? Result.Success();
        if (answer.IsSuccess)
        {
            lock (_gate)
            {
                _records.Add(new GroupMutationRecord(eventType, actorId, courseId, groupId, memberAccountId));
                _transactions.Add(transaction);
            }
            AfterRecord?.Invoke();
        }

        return ValueTask.FromResult(answer);
    }
}

/// <summary>
/// Reads the central Audit rows of ACC-06 group mutations from PostgreSQL through its own connection,
/// after the request's transaction is over, and maps them back to <see cref="GroupMutationRecord"/>
/// (a created group is the resource; for a member the account is the resource and the group a detail).
/// </summary>
internal static class CentralGroupAudit
{
    public static async Task<List<(GroupMutationRecord Record, string Outcome)>> ReadAsync(
        string connectionString, Guid courseId, CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand("""
            SELECT event_type, outcome, actor_id, course_id, resource_type, resource_id, details ->> 'groupId'
            FROM audit.audit_events
            WHERE course_id = @course AND event_type LIKE 'course.group.%'
            """, connection);
        command.Parameters.AddWithValue("course", courseId);
        await using var reader = await command.ExecuteReaderAsync(ct);
        var rows = new List<(GroupMutationRecord, string)>();
        while (await reader.ReadAsync(ct))
        {
            var resourceType = reader.GetString(4);
            var resource = Guid.Parse(reader.GetString(5));
            var group = resourceType == "Group" ? resource : Guid.Parse(reader.GetString(6));
            Guid? member = resourceType == "Account" ? resource : null;
            rows.Add((new GroupMutationRecord(reader.GetString(0), reader.GetGuid(2), reader.GetGuid(3), group, member),
                reader.GetString(1)));
        }

        return rows;
    }

    public static string ConnectionStringOf(DbContextOptions<GroupsDbContext> options)
    {
        using var db = new GroupsDbContext(options);
        return db.Database.GetConnectionString()!;
    }
}
