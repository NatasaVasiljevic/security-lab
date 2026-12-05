using Microsoft.EntityFrameworkCore;
using Npgsql;
using Platform.AssignmentPrerequisites.Domain;
using Platform.AssignmentPrerequisites.Infrastructure.Persistence;
using Testcontainers.PostgreSql;
using static Platform.AssignmentPrerequisites.Tests.Support.TestData;

namespace Platform.AssignmentPrerequisites.Tests;

// ASN-07: PostgreSQL skladište nad pravom bazom. Testcontainers pokreće privremeni PostgreSQL (ista verzija kao
// docker-compose), pa se testovi izvršavaju i u CI-ju, a ne samo uz lokalni .env. Potreban je pokrenut Docker.
[TestFixture]
[Category("Integration")]
[NonParallelizable]
public class PostgresStoreIntegrationTests
{
    private readonly PostgreSqlContainer _database = new PostgreSqlBuilder("postgres:17-alpine")
        .WithDatabase("asn07_store")
        .WithUsername("asn07_test")
        .WithPassword(Guid.NewGuid().ToString("N"))
        .Build();

    private string _connectionString = null!;

    private string _course = null!;

    [OneTimeSetUp]
    public async Task StartDatabaseAndMigrate()
    {
        await _database.StartAsync();
        _connectionString = _database.GetConnectionString();

        await using AssignmentPrerequisitesDbContext db = CreateContext();
        await db.Database.MigrateAsync();
    }

    [OneTimeTearDown]
    public async Task StopDatabase() => await _database.DisposeAsync();

    [SetUp]
    public void NewCourse() => _course = "it-" + Guid.NewGuid().ToString("N")[..20];

    [TearDown]
    public async Task DeleteTestRows()
    {
        await using AssignmentPrerequisitesDbContext db = CreateContext();
        await db.Prerequisites.Where(p => p.CourseId.StartsWith(_course)).ExecuteDeleteAsync();
    }

    [Test]
    public async Task Prerequisite_SurvivesNewContext()
    {
        Guid x = Guid.NewGuid();
        Guid y = Guid.NewGuid();

        await using (AssignmentPrerequisitesDbContext db = CreateContext())
        {
            AddPrerequisiteOutcome added = await new PostgresAssignmentPrerequisiteStore(db)
                .AddAsync(Requires(x, y, CompletionRequirement.PassedOrPartial, _course));
            Assert.That(added, Is.EqualTo(AddPrerequisiteOutcome.Added));
        }

        await using (AssignmentPrerequisitesDbContext db = CreateContext())
        {
            IReadOnlyList<AssignmentPrerequisite> stored =
                await new PostgresAssignmentPrerequisiteStore(db).GetForAssignmentAsync(x);

            Assert.That(stored, Has.Count.EqualTo(1));
            Assert.Multiple(() =>
            {
                Assert.That(stored[0].RequiredAssignmentId, Is.EqualTo(y));
                Assert.That(stored[0].CourseId, Is.EqualTo(_course));
                Assert.That(stored[0].CompletionRequirement, Is.EqualTo(CompletionRequirement.PassedOrPartial));
                Assert.That(stored[0].CreatedById, Is.EqualTo(Teacher));
                Assert.That(stored[0].CreatedAtUtc, Is.EqualTo(Now));
            });
        }
    }

    [Test]
    public async Task Duplicate_IsReportedAsOutcome()
    {
        Guid x = Guid.NewGuid();
        Guid y = Guid.NewGuid();

        await using AssignmentPrerequisitesDbContext db = CreateContext();
        var store = new PostgresAssignmentPrerequisiteStore(db);

        Assert.That(await store.AddAsync(Requires(x, y, course: _course)), Is.EqualTo(AddPrerequisiteOutcome.Added));
        Assert.That(await store.AddAsync(Requires(x, y, course: _course)), Is.EqualTo(AddPrerequisiteOutcome.Duplicate));
        Assert.That(await store.GetForCourseAsync(_course), Has.Count.EqualTo(1));
    }

    // Ista veza već postoji pod drugim kursom: provera u kursu je ne vidi, ali ON CONFLICT
    // vraća 0 upisanih redova, pa je ishod Duplicate umesto greške primarnog ključa.
    [Test]
    public async Task SameLinkInOtherCourse_IsDuplicate_WithoutException()
    {
        Guid x = Guid.NewGuid();
        Guid y = Guid.NewGuid();
        string otherCourse = _course + "-b";

        await using AssignmentPrerequisitesDbContext db = CreateContext();
        var store = new PostgresAssignmentPrerequisiteStore(db);

        await store.AddAsync(Requires(x, y, course: _course));
        AddPrerequisiteOutcome outcome = await store.AddAsync(Requires(x, y, course: otherCourse));

        Assert.That(outcome, Is.EqualTo(AddPrerequisiteOutcome.Duplicate));
        Assert.That(await store.GetForCourseAsync(otherCourse), Is.Empty);
    }

    [Test]
    public async Task Cycle_IsRejected_AndNothingIsWritten()
    {
        Guid a = Guid.NewGuid();
        Guid b = Guid.NewGuid();
        Guid c = Guid.NewGuid();

        await using AssignmentPrerequisitesDbContext db = CreateContext();
        var store = new PostgresAssignmentPrerequisiteStore(db);
        await store.AddAsync(Requires(b, a, course: _course));
        await store.AddAsync(Requires(c, b, course: _course));

        AddPrerequisiteOutcome outcome = await store.AddAsync(Requires(a, c, course: _course));

        Assert.That(outcome, Is.EqualTo(AddPrerequisiteOutcome.WouldCreateCycle));
        Assert.That(await store.GetForCourseAsync(_course), Has.Count.EqualTo(2));
    }

    // Dva zahteva u isto vreme, svaki sa svojom vezom ka bazi: A→B i B→A.
    // Zaključavanje kursa ih ređa, pa drugi vidi prvi upis i dobija WouldCreateCycle.
    [Test]
    public async Task ConcurrentOppositeLinks_OnlyOneIsAdded()
    {
        Guid a = Guid.NewGuid();
        Guid b = Guid.NewGuid();

        AddPrerequisiteOutcome[] outcomes = await Task.WhenAll(
            AddInOwnContextAsync(Requires(a, b, course: _course)),
            AddInOwnContextAsync(Requires(b, a, course: _course)));

        Assert.That(outcomes, Is.EquivalentTo(new[]
        {
            AddPrerequisiteOutcome.Added,
            AddPrerequisiteOutcome.WouldCreateCycle
        }));

        await using AssignmentPrerequisitesDbContext db = CreateContext();
        Assert.That(await new PostgresAssignmentPrerequisiteStore(db).GetForCourseAsync(_course), Has.Count.EqualTo(1));
    }

    [Test]
    public async Task ConcurrentSameLink_IsStoredOnce()
    {
        Guid x = Guid.NewGuid();
        Guid y = Guid.NewGuid();

        AddPrerequisiteOutcome[] outcomes = await Task.WhenAll(
            AddInOwnContextAsync(Requires(x, y, course: _course)),
            AddInOwnContextAsync(Requires(x, y, course: _course)));

        Assert.That(outcomes, Is.EquivalentTo(new[]
        {
            AddPrerequisiteOutcome.Added,
            AddPrerequisiteOutcome.Duplicate
        }));
    }

    [Test]
    public void SelfReference_IsRejectedByDatabase()
    {
        Guid x = Guid.NewGuid();

        PostgresException? error = Assert.ThrowsAsync<PostgresException>(() => InsertRawAsync(x, x, 1));

        Assert.That(error!.SqlState, Is.EqualTo(PostgresErrorCodes.CheckViolation));
        Assert.That(error.ConstraintName, Is.EqualTo("ck_prerequisites_not_self"));
    }

    [Test]
    public void UnknownCompletionRequirement_IsRejectedByDatabase()
    {
        PostgresException? error = Assert.ThrowsAsync<PostgresException>(
            () => InsertRawAsync(Guid.NewGuid(), Guid.NewGuid(), 99));

        Assert.That(error!.ConstraintName, Is.EqualTo("ck_prerequisites_completion_requirement"));
    }

    [Test]
    public async Task Remove_DeletesRow()
    {
        Guid x = Guid.NewGuid();
        Guid y = Guid.NewGuid();

        await using AssignmentPrerequisitesDbContext db = CreateContext();
        var store = new PostgresAssignmentPrerequisiteStore(db);
        await store.AddAsync(Requires(x, y, course: _course));

        Assert.That(await store.RemoveAsync(x, y), Is.True);
        Assert.That(await store.RemoveAsync(x, y), Is.False);
        Assert.That(await store.GetForAssignmentAsync(x), Is.Empty);
    }

    private async Task InsertRawAsync(Guid assignmentId, Guid requiredAssignmentId, short requirement)
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync();

        await using var command = new NpgsqlCommand(
            "INSERT INTO assignment_prerequisites.prerequisites " +
            "(assignment_id, required_assignment_id, course_id, completion_requirement, created_by_id, created_at_utc) " +
            "VALUES (@x, @y, @course, @requirement, @creator, now())",
            connection);
        command.Parameters.AddWithValue("x", assignmentId);
        command.Parameters.AddWithValue("y", requiredAssignmentId);
        command.Parameters.AddWithValue("course", _course);
        command.Parameters.AddWithValue("requirement", requirement);
        command.Parameters.AddWithValue("creator", Teacher);

        await command.ExecuteNonQueryAsync();
    }

    private async Task<AddPrerequisiteOutcome> AddInOwnContextAsync(AssignmentPrerequisite prerequisite)
    {
        await Task.Yield();
        await using AssignmentPrerequisitesDbContext db = CreateContext();
        return await new PostgresAssignmentPrerequisiteStore(db).AddAsync(prerequisite);
    }

    private AssignmentPrerequisitesDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<AssignmentPrerequisitesDbContext>();
        options.UseAssignmentPrerequisitesNpgsql(_connectionString);
        return new AssignmentPrerequisitesDbContext(options.Options);
    }
}
