
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Platform.Audit.Composition;
using Platform.Audit.Contracts;
using Platform.Membership.Application;
using Platform.Membership.Contracts;
using Platform.Membership.Domain;
using Platform.Membership.Infrastructure.Persistence;
using Testcontainers.PostgreSql;
using Platform.Membership.Tests.Testing;

namespace Platform.Membership.Tests.Delegations;

// ACC-07-2: delegacije na pravoj PostgreSQL bazi (Testcontainers, kao MembershipPostgresTests).
// Proverava: dodela + audit u istoj transakciji, opoziv, istorija ostaje, istek se beleži jednom.
[TestFixture]
[Category("Integration")]
[NonParallelizable]
public sealed class DelegationPostgresTests
{
    private static readonly Guid Teacher = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly AuditContext Audit = new(AuditActor.ForUser(Teacher), "acc07-postgres-test");
    private static readonly AuditContext ExpiryAudit =
        new(AuditActor.ForService(DelegationAuditEvents.ExpiryServiceId), "acc07-expiry-test");

    private readonly PostgreSqlContainer database = new PostgreSqlBuilder("postgres:17-alpine")
        .WithDatabase("delegation_tests")
        .WithUsername("delegation_tests")
        .WithPassword(Guid.NewGuid().ToString("N"))
        .Build();

    private TestContextFactory factory = null!;

    [OneTimeSetUp]
    public async Task StartDatabase()
    {
        await database.StartAsync();
        factory = new TestContextFactory(database.GetConnectionString());

        await using var db = factory.CreateDbContext();
        await db.Database.MigrateAsync();
        await AuditPersistenceExtensions.MigrateAuditDatabaseAsync(database.GetConnectionString());
    }

    [OneTimeTearDown]
    public async Task StopDatabase() => await database.DisposeAsync();

    [Test]
    public async Task Grant_is_stored_with_one_audit_record_and_works_only_until_expiry()
    {
        var store = Store();
        var now = DateTimeOffset.UtcNow;
        var delegation = NewDelegation(now, now.AddHours(1));

        var added = await store.AddAsync(delegation, Audit);

        Assert.That(added, Is.EqualTo(AddDelegationResult.Added));
        Assert.That((await store.ActiveActionsAsync(delegation.CourseId, delegation.GranteeId, now)).Value,
            Does.Contain("lab.read"));
        Assert.That((await store.ActiveActionsAsync(delegation.CourseId, delegation.GranteeId, now.AddHours(2))).Value,
            Is.Empty);
        Assert.That(await AuditCountAsync(AuditEventTypes.CourseDelegationGranted, delegation), Is.EqualTo(1));
    }

    [Test]
    public async Task Without_an_audit_record_the_grant_is_rolled_back()
    {
        var store = new EfDelegationStore(factory, new UnavailableAuditWriter());
        var now = DateTimeOffset.UtcNow;
        var delegation = NewDelegation(now, now.AddHours(1));

        var added = await store.AddAsync(delegation, Audit);

        Assert.That(added, Is.EqualTo(AddDelegationResult.AuditUnavailable));
        Assert.That((await Store().FindAsync(delegation.CourseId, delegation.Id)).Status, Is.EqualTo(ReadStatus.NotFound));
    }

    [Test]
    public async Task Revoke_ends_access_keeps_history_and_cannot_be_repeated()
    {
        var store = Store();
        var now = DateTimeOffset.UtcNow;
        var delegation = NewDelegation(now, now.AddDays(1));
        await store.AddAsync(delegation, Audit);

        var first = await store.RevokeAsync(delegation.CourseId, delegation.Id, Teacher, now.AddMinutes(1), Audit);
        var second = await store.RevokeAsync(delegation.CourseId, delegation.Id, Teacher, now.AddMinutes(2), Audit);

        Assert.That(first, Is.EqualTo(RevokeDelegationResult.Revoked));
        Assert.That(second, Is.EqualTo(RevokeDelegationResult.NotActive));
        Assert.That((await store.ActiveActionsAsync(delegation.CourseId, delegation.GranteeId, now.AddMinutes(3))).Value,
            Is.Empty);

        var stored = await store.FindAsync(delegation.CourseId, delegation.Id);
        Assert.That(stored.IsFound, Is.True);
        Assert.That(stored.Value!.RevokedBy, Is.EqualTo(Teacher));
        Assert.That(await AuditCountAsync(AuditEventTypes.CourseDelegationRevoked, delegation), Is.EqualTo(1));
    }

    [Test]
    public async Task Delegation_of_another_course_is_not_found()
    {
        var store = Store();
        var now = DateTimeOffset.UtcNow;
        var delegation = NewDelegation(now, now.AddDays(1));
        await store.AddAsync(delegation, Audit);

        var result = await store.RevokeAsync(Guid.NewGuid(), delegation.Id, Teacher, now, Audit);

        Assert.That(result, Is.EqualTo(RevokeDelegationResult.NotFound));
    }

    [Test]
    public async Task Two_simultaneous_revokes_succeed_only_once()
    {
        var store = Store();
        var now = DateTimeOffset.UtcNow;
        var delegation = NewDelegation(now, now.AddDays(1));
        await store.AddAsync(delegation, Audit);

        var results = await Task.WhenAll(
            store.RevokeAsync(delegation.CourseId, delegation.Id, Teacher, now.AddMinutes(1), Audit).AsTask(),
            store.RevokeAsync(delegation.CourseId, delegation.Id, Teacher, now.AddMinutes(1), Audit).AsTask());

        Assert.That(results.Count(r => r == RevokeDelegationResult.Revoked), Is.EqualTo(1));
        Assert.That(await AuditCountAsync(AuditEventTypes.CourseDelegationRevoked, delegation), Is.EqualTo(1));
    }

    [Test]
    public async Task Expiry_is_recorded_once_with_a_service_actor()
    {
        var store = Store();
        var now = DateTimeOffset.UtcNow;
        var delegation = NewDelegation(now, now.AddMinutes(1));
        await store.AddAsync(delegation, Audit);
        var later = now.AddMinutes(5);

        var pending = await store.ExpiredWithoutRecordAsync(later, 1000);
        var first = await store.RecordExpiryAsync(delegation.Id, later, ExpiryAudit);
        var second = await store.RecordExpiryAsync(delegation.Id, later, ExpiryAudit);

        Assert.That(pending.Value!.Select(d => d.Id), Does.Contain(delegation.Id));
        Assert.That(first, Is.EqualTo(RecordExpiryResult.Recorded));
        Assert.That(second, Is.EqualTo(RecordExpiryResult.NotPending));
        Assert.That(await AuditCountAsync(AuditEventTypes.CourseDelegationExpired, delegation), Is.EqualTo(1));
        Assert.That((await store.ExpiredWithoutRecordAsync(later, 1000)).Value!.Select(d => d.Id),
            Does.Not.Contain(delegation.Id));
    }

    [Test]
    public async Task Second_active_grant_of_the_same_action_is_rejected_and_not_audited()
    {
        var store = Store();
        var now = DateTimeOffset.UtcNow;
        var first = NewDelegation(now, now.AddDays(1));
        var second = TestDelegations.Grant(
            first.CourseId, first.GranteeId, first.Action, Teacher, now.AddMinutes(1), now.AddDays(2));

        var added = await store.AddAsync(first, Audit);
        var duplicate = await store.AddAsync(second, Audit);

        Assert.That(added, Is.EqualTo(AddDelegationResult.Added));
        Assert.That(duplicate, Is.EqualTo(AddDelegationResult.AlreadyActive));
        Assert.That((await store.FindAsync(second.CourseId, second.Id)).Status, Is.EqualTo(ReadStatus.NotFound));
        Assert.That(await AuditCountAsync(AuditEventTypes.CourseDelegationGranted, first), Is.EqualTo(1));
    }

    [Test]
    public async Task Two_simultaneous_grants_of_the_same_action_store_only_one()
    {
        var store = Store();
        var now = DateTimeOffset.UtcNow;
        var course = Guid.NewGuid();
        var grantee = Guid.NewGuid();
        var attempts = Enumerable.Range(0, 8)
            .Select(_ => TestDelegations.Grant(course, grantee, "lab.read", Teacher, now, now.AddDays(1)))
            .ToList();

        var results = await Task.WhenAll(attempts.Select(d => store.AddAsync(d, Audit).AsTask()));

        Assert.That(results.Count(r => r == AddDelegationResult.Added), Is.EqualTo(1));
        Assert.That(results.Count(r => r == AddDelegationResult.AlreadyActive), Is.EqualTo(attempts.Count - 1));
        Assert.That((await store.ListForCourseAsync(course)).Value, Has.Count.EqualTo(1));
        Assert.That(await AuditCountAsync(AuditEventTypes.CourseDelegationGranted, attempts[0]), Is.EqualTo(1));
    }

    // Pravilo važi po radnji: kad vlasnik rute doda svoju radnju u DelegationActions.Delegable,
    // druga radnja istog asistenta se ne blokira (ključ zaključavanja i provera uključuju radnju).
    [Test]
    public async Task Other_action_of_the_same_assistant_is_not_blocked()
    {
        var store = Store();
        var now = DateTimeOffset.UtcNow;
        var first = NewDelegation(now, now.AddDays(1));
        var other = TestDelegations.Grant(
            first.CourseId, first.GranteeId, "audit.events.read", Teacher, now, now.AddDays(1));

        Assert.That(await store.AddAsync(first, Audit), Is.EqualTo(AddDelegationResult.Added));
        Assert.That(await store.AddAsync(other, Audit), Is.EqualTo(AddDelegationResult.Added));
    }

    [Test]
    public async Task Same_action_can_be_granted_again_after_revoke()
    {
        var store = Store();
        var now = DateTimeOffset.UtcNow;
        var first = NewDelegation(now, now.AddDays(1));
        await store.AddAsync(first, Audit);
        await store.RevokeAsync(first.CourseId, first.Id, Teacher, now.AddMinutes(1), Audit);
        var again = TestDelegations.Grant(
            first.CourseId, first.GranteeId, first.Action, Teacher, now.AddMinutes(2), now.AddDays(1));

        Assert.That(await store.AddAsync(again, Audit), Is.EqualTo(AddDelegationResult.Added));
    }

    // Review #441, tačka 4: opoziv sa vremenom pročitanim pre isteka ne uspeva ako je istek već upisan.
    [Test]
    public async Task Recorded_expiry_blocks_a_late_revoke()
    {
        var store = Store();
        var now = DateTimeOffset.UtcNow;
        var delegation = NewDelegation(now, now.AddMinutes(1));
        await store.AddAsync(delegation, Audit);

        var expired = await store.RecordExpiryAsync(delegation.Id, now.AddMinutes(2), ExpiryAudit);
        var revoked = await store.RevokeAsync(
            delegation.CourseId, delegation.Id, Teacher, now.AddSeconds(59), Audit);

        Assert.That(expired, Is.EqualTo(RecordExpiryResult.Recorded));
        Assert.That(revoked, Is.EqualTo(RevokeDelegationResult.NotActive));
        Assert.That((await store.FindAsync(delegation.CourseId, delegation.Id)).Value!.RevokedAt, Is.Null);
        Assert.That(await AuditCountAsync(AuditEventTypes.CourseDelegationExpired, delegation), Is.EqualTo(1));
        Assert.That(await AuditCountAsync(AuditEventTypes.CourseDelegationRevoked, delegation), Is.EqualTo(0));
    }

    // Review #441, tačka 4: istovremeni opoziv (vreme pre isteka) i zapis isteka (vreme posle isteka):
    // uspeva tačno jedan, i u auditu je tačno jedan događaj.
    [Test]
    public async Task Simultaneous_revoke_and_expiry_record_leave_exactly_one_audit_event()
    {
        var store = Store();
        var now = DateTimeOffset.UtcNow;

        for (var i = 0; i < 10; i++)
        {
            var delegation = NewDelegation(now, now.AddMinutes(1));
            await store.AddAsync(delegation, Audit);

            var revoke = store.RevokeAsync(
                delegation.CourseId, delegation.Id, Teacher, now.AddSeconds(59), Audit).AsTask();
            var expiry = store.RecordExpiryAsync(delegation.Id, now.AddMinutes(2), ExpiryAudit).AsTask();
            await Task.WhenAll(revoke, expiry);

            var successes = (revoke.Result == RevokeDelegationResult.Revoked ? 1 : 0)
                            + (expiry.Result == RecordExpiryResult.Recorded ? 1 : 0);
            var events = await AuditCountAsync(AuditEventTypes.CourseDelegationRevoked, delegation)
                         + await AuditCountAsync(AuditEventTypes.CourseDelegationExpired, delegation);

            Assert.That(successes, Is.EqualTo(1), $"Pokušaj {i}: {revoke.Result} / {expiry.Result}");
            Assert.That(events, Is.EqualTo(1), $"Pokušaj {i}");
        }
    }

    // Review #441, tačka 4: provera važenja ima i donju granicu GrantedAt <= now.
    [Test]
    public async Task Access_starts_at_GrantedAt()
    {
        var store = Store();
        var now = DateTimeOffset.UtcNow;
        var delegation = NewDelegation(now, now.AddHours(1));
        await store.AddAsync(delegation, Audit);

        var before = await store.ActiveActionsAsync(delegation.CourseId, delegation.GranteeId, now.AddSeconds(-1));
        var at = await store.ActiveActionsAsync(delegation.CourseId, delegation.GranteeId, now);

        Assert.That(before.Value, Is.Empty);
        Assert.That(at.Value, Does.Contain("lab.read"));
    }

    private EfDelegationStore Store() =>
        new(factory, new PostgresTransactionalAuditWriter(TimeProvider.System));

    private static CourseDelegation NewDelegation(DateTimeOffset now, DateTimeOffset expiresAt) =>
        TestDelegations.Grant(Guid.NewGuid(), Guid.NewGuid(), "lab.read", Teacher, now, expiresAt);

    private async Task<long> AuditCountAsync(string eventType, CourseDelegation delegation)
    {
        await using var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync();

        await using var command = new NpgsqlCommand(
            "SELECT count(*) FROM audit.audit_events "
            + "WHERE event_type = @type AND course_id = @course AND resource_id = @resource",
            connection);

        command.Parameters.AddWithValue("type", eventType);
        command.Parameters.AddWithValue("course", delegation.CourseId);
        command.Parameters.AddWithValue("resource", delegation.GranteeId.ToString("D"));

        return (long)(await command.ExecuteScalarAsync())!;
    }

    private sealed class UnavailableAuditWriter : ITransactionalAuditWriter
    {
        public ValueTask<AuditWriteResult> WriteAsync(
            AuditEventDraft draft,
            AuditContext context,
            DbTransaction transaction,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(AuditWriteResult.Unavailable());
    }

    private sealed class TestContextFactory(string connectionString) : IDbContextFactory<MembershipDbContext>
    {
        public MembershipDbContext CreateDbContext() =>
            new(new DbContextOptionsBuilder<MembershipDbContext>()
                .UseNpgsql(connectionString, npgsql =>
                    npgsql.MigrationsHistoryTable("__EFMigrationsHistory", MembershipDbContext.Schema))
                .Options);
    }
}
