using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Platform.Access.Application.Options;
using Platform.Access.Application.Services;
using Platform.Access.Contracts;
using Platform.Access.Domain.Constants;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Access.Infrastructure.Catalog;
using Platform.Access.Infrastructure.Policies;
using Platform.Access.Infrastructure.Resources;
using Platform.Audit.Composition;
using Platform.Audit.Contracts;
using Platform.Membership.Application;
using Platform.Membership.Contracts;
using Platform.Membership.Domain;
using Platform.Membership.Infrastructure.AccessControl;
using Platform.Membership.Infrastructure.Courses;
using Platform.Membership.Infrastructure.Delegations;
using Platform.Membership.Infrastructure.Persistence;
using Platform.Membership.Tests.Testing;
using Testcontainers.PostgreSql;

namespace Platform.Membership.Tests.Delegations;

// ACC-07-9: kriterijum specifikacije, na pravoj PostgreSQL bazi i sa pravim pravilima Tima 3:
// "Po isteku delegacije pristup prestaje i postoji zapis o promeni."
// Ceo put: dodela -> pristup -> istek -> pristup prestaje -> zapis o isteku (tacno jednom).
[TestFixture]
[Category("Integration")]
[NonParallelizable]
public sealed class DelegationAcceptancePostgresTests
{
    private static readonly Guid Course = DevelopmentCourses.SecurityLab;
    private static readonly DateTimeOffset Granted = new(2026, 11, 22, 10, 0, 0, TimeSpan.Zero);
    private static readonly ResourceRef Lab = new("laboratory", "acceptance-lab");

    private readonly PostgreSqlContainer database = new PostgreSqlBuilder("postgres:17-alpine")
        .WithDatabase("delegation_acceptance")
        .WithUsername("delegation_acceptance")
        .WithPassword(Guid.NewGuid().ToString("N"))
        .Build();

    private TestContextFactory factory = null!;

    [OneTimeSetUp]
    public async Task StartDatabase()
    {
        await database.StartAsync();
        factory = new TestContextFactory(database.GetConnectionString());

        // Iste migracije kao u produkciji: Membership (EF) i Audit (Tim 12).
        await using var db = factory.CreateDbContext();
        await db.Database.MigrateAsync();
        await AuditPersistenceExtensions.MigrateAuditDatabaseAsync(database.GetConnectionString());
    }

    [OneTimeTearDown]
    public async Task StopDatabase() => await database.DisposeAsync();

    [Test]
    public async Task Access_ends_at_expiry_and_every_change_is_recorded()
    {
        // Sat koji test pomera; isti sat koriste servis, citac i pozadinski posao.
        var clock = new MutableTimeProvider(Granted);
        var writer = new PostgresTransactionalAuditWriter(TimeProvider.System);
        // Posle main-a (Tim 21, ICourseEnrollmentLock) upis bez lock-a kursa vraća Unavailable.
        // Kurs ovde nije u bazi ACC-01, pa lock kaže da je otvoren (kao MembershipPostgresTests).
        var members = new EfMembershipStore(factory, writer, new OpenFixtureCourse());
        var delegations = new EfDelegationStore(factory, writer);
        var teacher = Guid.NewGuid();
        var assistant = Guid.NewGuid();
        var setupAudit = new AuditContext(AuditActor.ForUser(teacher), "acc07-acceptance-setup");

        var teacherAdded = await members.AddAsync(
            CourseMember.Enroll(Course, teacher, MemberRole.Teacher, teacher, Granted).Value!, setupAudit);
        var assistantAdded = await members.AddAsync(
            CourseMember.Enroll(Course, assistant, MemberRole.Assistant, teacher, Granted).Value!, setupAudit);
        Assert.That(teacherAdded, Is.EqualTo(AddMemberResult.Added));
        Assert.That(assistantAdded, Is.EqualTo(AddMemberResult.Added));

        // 1. Nastavnik daje asistentu lab.read na jedan dan (pravi servis, prava baza).
        var grant = await new GrantDelegationService(
                DelegationTestAccess.AllowAll(DelegationActions.Grant),
                new DevelopmentCourseReader(),
                new FakeAccountStatusReader().With(assistant, AccountState.Active),
                members,
                delegations,
                clock)
            .GrantAsync(
                TestAccess.Subject(teacher), Course, assistant, "lab.read", Granted.AddDays(1), "acc07-acceptance");
        Assert.That(grant.Outcome, Is.EqualTo(DelegationOutcome.Granted));
        var delegation = grant.Delegation!;

        // 2. Provera pristupa Tima 3 kroz nas citac (baza, serversko vreme, bez kesa).
        var access = Access(new StoreMembershipReader(members, delegations, clock));
        clock.Now = Granted.AddHours(1);
        var during = await LabRead(access, assistant);
        clock.Now = Granted.AddDays(1);
        var afterExpiry = await LabRead(access, assistant);

        Assert.That(during, Is.EqualTo(AccessOutcome.Allow));
        Assert.That(afterExpiry, Is.EqualTo(AccessOutcome.Deny));

        // 3. Zapis o promeni: dodela je vec u auditu, a pozadinski posao upisuje istek.
        // Dva kruga zaredom: istek se belezi samo jednom.
        var recorder = new DelegationExpiryRecorder(
            delegations, clock, NullLogger<DelegationExpiryRecorder>.Instance);
        await recorder.RecordExpiredAsync(CancellationToken.None);
        await recorder.RecordExpiredAsync(CancellationToken.None);

        Assert.That(await AuditCountAsync(AuditEventTypes.CourseDelegationGranted, delegation), Is.EqualTo(1));
        Assert.That(await AuditCountAsync(AuditEventTypes.CourseDelegationExpired, delegation), Is.EqualTo(1));
        var stored = await delegations.FindAsync(Course, delegation.Id);
        Assert.That(stored.Value!.ExpiryRecordedAt, Is.Not.Null);
    }

    private sealed class OpenFixtureCourse : ICourseEnrollmentLock
    {
        public ValueTask<CourseEnrollmentLockResult> LockForEnrollmentAsync(
            Guid courseId, System.Data.Common.DbTransaction transaction, CancellationToken cancellationToken = default) =>
            cancellationToken.IsCancellationRequested
                ? ValueTask.FromCanceled<CourseEnrollmentLockResult>(cancellationToken)
                : ValueTask.FromResult(CourseEnrollmentLockResult.Open);
    }

    // Prava pravila Tima 3 (CourseRolePolicies) nad nasim citacem clanstva.
    private static IAccessDecision Access(IMembershipReader reader)
    {
        var resources = new InMemoryResourceDescriptorResolver();
        resources.SetCourse(Lab, Course);
        var registry = new InMemoryAccessPolicyRegistry();
        foreach (var definition in CourseRolePolicies.All)
        {
            registry.Register(definition.Action.Id, new CourseRoleAccessPolicy(definition, reader, resources));
        }

        return new DefaultDenyAccessDecision(
            new InMemoryActionCatalog(), registry, new NoAuditWriter(), new AccessDecisionOptions());
    }

    private static async Task<AccessOutcome> LabRead(IAccessDecision access, Guid accountId)
    {
        var decision = await access.DecideAsync(new AccessRequest(
            new SubjectRef(accountId.ToString("D"), AccountState.Active), AccessActions.LabRead.Id, Lab, "corr"));
        return decision.Outcome;
    }

    // Broji audit zapise date vrste za ovu delegaciju direktno u audit tabeli Tima 12.
    private async Task<long> AuditCountAsync(string eventType, CourseDelegation delegation)
    {
        await using var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT count(*) FROM audit.audit_events "
            + "WHERE event_type = @type AND course_id = @course AND details->>'delegationId' = @id",
            connection);
        command.Parameters.AddWithValue("type", eventType);
        command.Parameters.AddWithValue("course", delegation.CourseId);
        command.Parameters.AddWithValue("id", delegation.Id.ToString("D"));
        return (long)(await command.ExecuteScalarAsync())!;
    }

    private sealed class MutableTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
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