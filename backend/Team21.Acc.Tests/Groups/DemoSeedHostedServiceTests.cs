using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.Internal;
using Microsoft.Extensions.Logging;
using Npgsql;
using Team21.Acc.Api.Groups;
using Team21.Acc.Infrastructure.Common;
using Team21.Acc.Infrastructure.Courses.Data;
using Team21.Acc.Infrastructure.Groups.Data;
using Team21.Acc.Infrastructure.Groups.Fakes;
using Team21.Acc.Tests.Support;

namespace Team21.Acc.Tests.Groups;

/// <summary>
/// ACC-06 demo seed isolation (M2-05), through the real <see cref="DemoSeedHostedService"/>,
/// <see cref="DemoGroupsSeeder"/> and ACC-01 <see cref="CourseDevelopmentSeed"/> on EF in memory.
/// Demo rows appear only in Development with an explicit Team21:DemoSeed:Enabled=true; otherwise no
/// service scope is created, so no database service is resolved and nothing is read or written.
/// </summary>
public class DemoSeedHostedServiceTests
{
    private InMemoryDatabaseRoot _root = null!;
    private string _coursesDb = null!;
    private string _groupsDb = null!;
    private RecordingLogger<DemoSeedHostedService> _logger = null!;

    [SetUp]
    public void EmptyDatabases()
    {
        _root = new InMemoryDatabaseRoot();
        _coursesDb = Guid.NewGuid().ToString();
        _groupsDb = Guid.NewGuid().ToString();
        _logger = new RecordingLogger<DemoSeedHostedService>();
    }

    // DS01. Default off: missing, false or malformed opt-in in Development seeds nothing
    [TestCase(null)]
    [TestCase("false")]
    [TestCase("")]
    [TestCase("yes")]
    [TestCase("1")]
    public async Task Development_WithoutValidOptIn_TouchesNoDatabase(string? enabled)
    {
        var scopes = new CountingScopeFactory(BuildServices());

        await NewService(scopes, "Development", enabled).StartAsync(CancellationToken.None);

        Assert.That(scopes.Created, Is.Zero, "no scope, so no database service was resolved");
        Assert.That(await CountsAsync(), Is.EqualTo((0, 0, 0, 0)));
    }

    // DS02. Production and every other environment never seed, even with the opt-in set
    [TestCase("Production")]
    [TestCase("Staging")]
    [TestCase("Testing")]
    public async Task NonDevelopment_EvenWithOptIn_TouchesNoDatabase(string environment)
    {
        var scopes = new CountingScopeFactory(BuildServices());

        await NewService(scopes, environment, "true").StartAsync(CancellationToken.None);

        Assert.That(scopes.Created, Is.Zero);
        Assert.That(await CountsAsync(), Is.EqualTo((0, 0, 0, 0)));
    }

    // DS03. The explicit standalone demo still works
    [TestCase("true")]
    [TestCase("True")]
    public async Task Development_WithOptIn_SeedsDemoCoursesAndGroups(string enabled)
    {
        await NewService(new CountingScopeFactory(BuildServices()), "Development", enabled)
            .StartAsync(CancellationToken.None);

        // 3 ACC-01 sample courses; groups A and B; StudentA and StudentB; 3 audiences; 1 grant
        Assert.That(await CountsAsync(), Is.EqualTo((3, 2, 2, 3)));
    }

    [Test]
    public async Task Development_RejectedCourseSeed_DoesNotSeedGroups()
    {
        using var services = BuildServices();
        var scopes = new CountingScopeFactory(services);
        // Host environment matching is case-insensitive; the course seed requires the canonical name.
        await NewService(scopes, "development", "true").StartAsync(CancellationToken.None);

        Assert.That(scopes.Created, Is.EqualTo(1));
        Assert.That(await CountsAsync(), Is.EqualTo((0, 0, 0, 0)));
        Assert.That(_logger.Entries, Has.Some.Matches<RecordedLog>(entry =>
            entry.Level == LogLevel.Warning && entry.Message.Contains("course seeding failed (Forbidden)")));
    }

    // DS04. A second start adds nothing
    [Test]
    public async Task Development_WithOptIn_SeedingTwiceIsIdempotent()
    {
        var services = BuildServices();
        await NewService(new CountingScopeFactory(services), "Development", "true").StartAsync(CancellationToken.None);
        var first = await CountsAsync();

        await NewService(new CountingScopeFactory(services), "Development", "true").StartAsync(CancellationToken.None);

        Assert.That(await CountsAsync(), Is.EqualTo(first));
    }

    // DS05. Spec 2.1 (history kept). A membership removed after seeding stays removed on restart.
    [Test]
    public async Task Development_WithOptIn_DoesNotRestoreRemovedMembership()
    {
        var services = BuildServices();
        await NewService(new CountingScopeFactory(services), "Development", "true").StartAsync(CancellationToken.None);
        await using (var db = GroupsDb())
        {
            var member = await db.GroupMembers.SingleAsync(m => m.UserId == DemoIds.StudentA);
            member.IsDeleted = true;
            member.DeletedAt = DateTime.UtcNow;
            member.DeletedBy = DemoIds.Teacher;
            await db.SaveChangesAsync();
        }

        await NewService(new CountingScopeFactory(services), "Development", "true").StartAsync(CancellationToken.None);

        await using var check = GroupsDb();
        var rows = await check.GroupMembers
            .IgnoreQueryFilters([TeamDbContextBase.SoftDeleteFilter])
            .Where(m => m.UserId == DemoIds.StudentA)
            .ToListAsync();
        Assert.That(rows, Has.Count.EqualTo(1));
        Assert.That(rows[0].IsDeleted, Is.True);
    }

    // DS06. An already cancelled start throws and creates no scope
    [Test]
    public void Development_WithOptIn_CancelledBeforeStart_Propagates()
    {
        var scopes = new CountingScopeFactory(BuildServices());
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.ThrowsAsync<OperationCanceledException>(() =>
            NewService(scopes, "Development", "true").StartAsync(cts.Token));
        Assert.That(scopes.Created, Is.Zero);
    }

    // DS07. Cancellation during seeding is not swallowed by the database error handling
    [Test]
    public void Development_WithOptIn_CancelledWhileSeeding_Propagates()
    {
        using var cts = new CancellationTokenSource();
        var services = BuildServices(courses: provider =>
        {
            cts.Cancel();
            return provider.GetRequiredService<CoursesDbContext>();
        });

        Assert.ThrowsAsync(Is.InstanceOf<OperationCanceledException>(), () =>
            NewService(new CountingScopeFactory(services), "Development", "true").StartAsync(cts.Token));
    }

    // DS08. A defect is not hidden as "database unavailable"
    [Test]
    public void Development_WithOptIn_UnexpectedFailure_Propagates()
    {
        var services = BuildServices(courses: _ => throw new InvalidOperationException("seed defect"));

        Assert.ThrowsAsync<InvalidOperationException>(() =>
            NewService(new CountingScopeFactory(services), "Development", "true").StartAsync(CancellationToken.None));
    }

    // DS09. SEC-02, OPS-07. Unreachable database: the api still starts and the warning carries no
    // connection details. Port 1 on loopback refuses at once; no server is contacted.
    [Test]
    public async Task Development_WithOptIn_DatabaseUnavailable_LogsWithoutConnectionDetails()
    {
        const string secret = "not-a-real-password-m2-05";
        var connection = $"Host=127.0.0.1;Port=1;Database=demo;Username=demo-user;Password={secret};Timeout=3";
        var services = new ServiceCollection();
        services.AddTeamDbContext<CoursesDbContext>(connection, CoursesDbContext.SchemaName);
        services.AddScoped<ICoursesDbContext>(p => p.GetRequiredService<CoursesDbContext>());
        services.AddTeamDbContext<GroupsDbContext>(connection, GroupsDbContext.SchemaName);
        services.AddScoped<IGroupsDbContext>(p => p.GetRequiredService<GroupsDbContext>());
        services.AddScoped<DemoGroupsSeeder>();

        await NewService(new CountingScopeFactory(services.BuildServiceProvider()), "Development", "true")
            .StartAsync(CancellationToken.None);

        var warning = _logger.Entries.Single(e => e.Level == LogLevel.Warning);
        Assert.That(warning.Message, Does.Contain("Demo seed skipped"));
        Assert.That(warning.Exception, Is.Null, "the driver exception and its message are not logged");
        Assert.That(warning.Message, Does.Not.Contain(secret).And.Not.Contain("demo-user").And.Not.Contain("127.0.0.1"));
    }

    // DS10. Only "no usable database" is skipped. Integrity violations and other database errors are
    // defects and propagate, even when EF wraps them in DbUpdateException.
    [TestCase(PostgresErrorCodes.UniqueViolation, true)]
    [TestCase(PostgresErrorCodes.ForeignKeyViolation, true)]
    [TestCase(PostgresErrorCodes.CheckViolation, true)]
    [TestCase(PostgresErrorCodes.NotNullViolation, true)]
    [TestCase(PostgresErrorCodes.UndefinedColumn, true)]
    [TestCase(PostgresErrorCodes.UndefinedTable, false)]
    [TestCase(PostgresErrorCodes.InvalidCatalogName, false)]
    [TestCase(PostgresErrorCodes.InvalidSchemaName, false)]
    [TestCase(PostgresErrorCodes.InvalidPassword, false)]
    [TestCase(PostgresErrorCodes.ConnectionFailure, false)]
    [TestCase(PostgresErrorCodes.CannotConnectNow, false)]
    public void Development_WithOptIn_OnlyUnavailableDatabaseIsSkipped(string sqlState, bool propagates)
    {
        var failure = new DbUpdateException("save failed",
            new PostgresException("server error", "ERROR", "ERROR", sqlState));
        var services = BuildServices(courses: _ => throw failure);
        var start = () => NewService(new CountingScopeFactory(services), "Development", "true")
            .StartAsync(CancellationToken.None);

        if (propagates)
        {
            Assert.That(Assert.ThrowsAsync<DbUpdateException>(() => start()), Is.SameAs(failure));
            Assert.That(_logger.Entries.Where(e => e.Level == LogLevel.Warning), Is.Empty);
        }
        else
        {
            Assert.DoesNotThrowAsync(() => start());
            var warning = _logger.Entries.Single(e => e.Level == LogLevel.Warning);
            Assert.That(warning.Message, Does.Contain(sqlState).And.Not.Contain("server error"));
        }
    }

    private DemoSeedHostedService NewService(IServiceScopeFactory scopes, string environment, string? enabled)
    {
        var settings = new Dictionary<string, string?>();
        if (enabled is not null)
            settings[DemoSeedHostedService.EnabledKey] = enabled;

        return new DemoSeedHostedService(
            scopes,
            new HostingEnvironment { EnvironmentName = environment },
            new ConfigurationBuilder().AddInMemoryCollection(settings).Build(),
            _logger);
    }

    private ServiceProvider BuildServices(Func<IServiceProvider, ICoursesDbContext>? courses = null)
    {
        var services = new ServiceCollection();
        services.AddDbContext<CoursesDbContext>(o => o.UseInMemoryDatabase(_coursesDb, _root));
        services.AddDbContext<GroupsDbContext>(o => o.UseInMemoryDatabase(_groupsDb, _root));
        services.AddScoped(courses ?? (p => p.GetRequiredService<CoursesDbContext>()));
        services.AddScoped<IGroupsDbContext>(p => p.GetRequiredService<GroupsDbContext>());
        services.AddScoped<DemoGroupsSeeder>();
        return services.BuildServiceProvider();
    }

    private GroupsDbContext GroupsDb() =>
        new(new DbContextOptionsBuilder<GroupsDbContext>().UseInMemoryDatabase(_groupsDb, _root).Options);

    // Soft deleted rows included, so a hidden insert or restore would show
    private async Task<(int Courses, int Groups, int Members, int Audiences)> CountsAsync()
    {
        await using var courses = new CoursesDbContext(
            new DbContextOptionsBuilder<CoursesDbContext>().UseInMemoryDatabase(_coursesDb, _root).Options);
        await using var groups = GroupsDb();
        return (
            await courses.Courses.IgnoreQueryFilters().CountAsync(),
            await groups.Groups.IgnoreQueryFilters().CountAsync(),
            await groups.GroupMembers.IgnoreQueryFilters().CountAsync(),
            await groups.MaterialAudiences.IgnoreQueryFilters().CountAsync());
    }

    // Counts scopes, the only way the hosted service reaches database services
    private sealed class CountingScopeFactory(IServiceProvider provider) : IServiceScopeFactory
    {
        private readonly IServiceScopeFactory _inner = provider.GetRequiredService<IServiceScopeFactory>();

        public int Created { get; private set; }

        public IServiceScope CreateScope()
        {
            Created++;
            return _inner.CreateScope();
        }
    }
}
