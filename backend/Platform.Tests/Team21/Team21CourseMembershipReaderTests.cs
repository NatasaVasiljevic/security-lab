using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Npgsql;
using Platform.Access.Contracts;
using Platform.Api.Modules.Laboratories.Infrastructure;
using Platform.Api.Modules.Team21.Integration;
using Platform.Membership.Application;
using Platform.Membership.Domain;
using Platform.Membership.Contracts;
using Platform.Membership.Infrastructure.Persistence;
using Team21.Acc.Core.Groups.Visibility;
using Team21.Acc.Core.Groups.Visibility.Interfaces;
using AccessCourseRole = Platform.Access.Domain.Enums.CourseRole;
using AccessMembership = Platform.Access.Domain.Models.CourseMembership;
using MembershipStatus = Platform.Access.Domain.Enums.MembershipStatus;

namespace Platform.Tests.Team21;

public class Team21CourseMembershipReaderTests
{
    private static readonly Guid AccountId = Guid.NewGuid();
    private static readonly Guid CourseId = Guid.NewGuid();
    private static readonly Guid LabCourseId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid LabTeacherId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    [TestCase(AccessCourseRole.Student, CourseRole.Student)]
    [TestCase(AccessCourseRole.Assistant, CourseRole.Assistant)]
    [TestCase(AccessCourseRole.Teacher, CourseRole.Teacher)]
    public async Task FindAsync_MapsActiveRolesWithoutGrantingReview(AccessCourseRole role, CourseRole expected)
    {
        using var cancellation = new CancellationTokenSource();
        var source = new TestMembershipReader((accountId, courseId, ct) =>
        {
            Assert.That(accountId, Is.EqualTo(AccountId));
            Assert.That(courseId, Is.EqualTo(CourseId));
            Assert.That(ct, Is.EqualTo(cancellation.Token));
            return ValueTask.FromResult<AccessMembership?>(Membership(role: role));
        });

        var result = await CreateReader(source).FindAsync(AccountId, CourseId, cancellation.Token);

        Assert.That(result, Is.EqualTo(new CourseMembership(CourseId, expected, Active: true, CanReview: false)));
    }

    [TestCase(MembershipStatus.Left)]
    [TestCase(MembershipStatus.Suspended)]
    [TestCase(MembershipStatus.Unknown)]
    public async Task FindAsync_MembershipIsNotActive_ReturnsNoMembership(MembershipStatus status)
    {
        var result = await ReadAsync(Membership(status: status));

        Assert.That(result, Is.Null);
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task FindAsync_MembershipHasDifferentIds_ReturnsNoMembership(bool differentAccount)
    {
        var membership = differentAccount
            ? Membership() with { AccountId = Guid.NewGuid() }
            : Membership() with { CourseId = Guid.NewGuid() };

        Assert.That(await ReadAsync(membership), Is.Null);
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task FindAsync_EmptyId_SkipsSource(bool emptyAccount)
    {
        var source = new TestMembershipReader((_, _, _) => ValueTask.FromResult<AccessMembership?>(Membership()));
        var result = await CreateReader(source).FindAsync(
            emptyAccount ? Guid.Empty : AccountId, emptyAccount ? CourseId : Guid.Empty);

        Assert.That(result, Is.Null);
        Assert.That(source.Calls, Is.Zero);
    }

    [Test]
    public async Task FindAsync_MissingOrUnknownRole_ReturnsNoMembership()
    {
        Assert.That(await ReadAsync(null), Is.Null);
        Assert.That(await ReadAsync(Membership(role: AccessCourseRole.Unknown)), Is.Null);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void FindAsync_SourceFailure_IsNotAnAbsenceOfMembership(bool technicalFailure)
    {
        Exception failure = technicalFailure
            ? new TimeoutException("Test source timeout.")
            : new InvalidOperationException("Test source defect.");
        var source = new TestMembershipReader((_, _, _) => ValueTask.FromException<AccessMembership?>(failure));

        var actual = Assert.CatchAsync<Exception>(() => CreateReader(source).FindAsync(AccountId, CourseId));
        Assert.That(actual, Is.SameAs(failure));
    }

    [Test]
    public void FindAsync_CallerCancelsDuringDatabaseFailure_PreservesCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        var source = new TestMembershipReader((_, _, _) =>
        {
            cancellation.Cancel();
            return ValueTask.FromException<AccessMembership?>(new TimeoutException("Test source timeout."));
        });

        var error = Assert.CatchAsync<OperationCanceledException>(() =>
            CreateReader(source).FindAsync(AccountId, CourseId, cancellation.Token));
        Assert.That(error!.CancellationToken, Is.EqualTo(cancellation.Token));
    }

    [Test]
    public void FindAsync_AlreadyCanceled_SkipsSource()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var source = new TestMembershipReader((_, _, _) => ValueTask.FromResult<AccessMembership?>(Membership()));

        var result = CreateReader(source).FindAsync(AccountId, CourseId, cancellation.Token);

        Assert.That(result.IsCanceled, Is.True);
        Assert.That(source.Calls, Is.Zero);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task FindAsync_CanceledDuringLookup_PreservesCancellation(bool sourceReturnsMembership)
    {
        using var cancellation = new CancellationTokenSource();
        var source = new TestMembershipReader((_, _, ct) =>
        {
            cancellation.Cancel();
            return sourceReturnsMembership
                ? ValueTask.FromResult<AccessMembership?>(Membership())
                : ValueTask.FromCanceled<AccessMembership?>(ct);
        });

        var result = CreateReader(source).FindAsync(AccountId, CourseId, cancellation.Token);
        await Task.WhenAny(result);

        Assert.That(result.IsCanceled, Is.True);
    }

    [TestCase("Production")]
    [TestCase("Testing")]
    public async Task Host_UsesSharedMembershipSource(string environment)
    {
        var source = new TestMembershipReader((_, _, _) => ValueTask.FromResult<AccessMembership?>(Membership()));
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(environment);
            builder.ConfigureLogging(logging => logging.ClearProviders());
            builder.ConfigureTestServices(services => services.Replace(ServiceDescriptor.Singleton<IMembershipReader>(source)));
        });

        await using var scope = factory.Services.CreateAsyncScope();
        await using var otherScope = factory.Services.CreateAsyncScope();
        var reader = scope.ServiceProvider.GetRequiredService<ICourseMembershipReader>();
        var result = await reader.FindAsync(AccountId, CourseId);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(reader, Is.TypeOf<Team21CourseMembershipReader>());
            Assert.That(scope.ServiceProvider.GetServices<ICourseMembershipReader>(), Is.EqualTo(new[] { reader }));
            Assert.That(otherScope.ServiceProvider.GetRequiredService<ICourseMembershipReader>(), Is.Not.SameAs(reader));
            Assert.That(result, Is.EqualTo(new CourseMembership(CourseId, CourseRole.Teacher, Active: true, CanReview: false)));
            Assert.That(source.Calls, Is.EqualTo(1));
        }
    }

    [TestCase(MemberRole.Teacher, CourseRole.Teacher)]
    [TestCase(MemberRole.Student, CourseRole.Student)]
    [TestCase(MemberRole.Assistant, CourseRole.Assistant)]
    public async Task Development_MapsActiveStoreRoles(MemberRole role, CourseRole expected)
    {
        using var cancellation = new CancellationTokenSource();
        var store = new Mock<IMembershipStore>();
        store.Setup(s => s.FindActiveAsync(CourseId, AccountId, cancellation.Token))
            .ReturnsAsync(ReadResult<CourseMember>.Found(NewMember(role)));

        var result = await DevelopmentReader(store.Object).FindAsync(AccountId, CourseId, cancellation.Token);

        Assert.That(result, Is.EqualTo(new CourseMembership(CourseId, expected, Active: true, CanReview: false)));
        store.Verify(s => s.FindActiveAsync(CourseId, AccountId, cancellation.Token), Times.Once);
    }

    [Test]
    public async Task Development_MissingOrMismatchedMembership_IsDenied()
    {
        var store = new Mock<IMembershipStore>();
        store.Setup(s => s.FindActiveAsync(CourseId, AccountId, default)).ReturnsAsync(ReadResult<CourseMember>.NotFound);
        var reader = DevelopmentReader(store.Object);
        Assert.That(await reader.FindAsync(AccountId, CourseId), Is.Null);

        foreach (var member in new[]
        {
            NewMember(MemberRole.Teacher, accountId: Guid.NewGuid()),
            NewMember(MemberRole.Teacher, courseId: Guid.NewGuid())
        })
        {
            store.Setup(s => s.FindActiveAsync(CourseId, AccountId, default)).ReturnsAsync(ReadResult<CourseMember>.Found(member));
            Assert.That(await reader.FindAsync(AccountId, CourseId), Is.Null);
        }
    }

    [TestCase(MemberRole.Student, MemberStatus.Left)]
    [TestCase(MemberRole.Teacher, MemberStatus.Suspended)]
    [TestCase((MemberRole)99, MemberStatus.Active)]
    public async Task Development_InactiveOrUnsupportedMembership_IsDenied(MemberRole role, MemberStatus status)
    {
        await using var db = new MembershipDbContext(new DbContextOptionsBuilder<MembershipDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var member = NewMember(MemberRole.Student);
        var entry = db.Entry(member);
        entry.Property(m => m.Status).CurrentValue = status;
        entry.Property(m => m.Role).CurrentValue = role;
        var store = new Mock<IMembershipStore>();
        store.Setup(s => s.FindActiveAsync(CourseId, AccountId, default)).ReturnsAsync(ReadResult<CourseMember>.Found(member));

        Assert.That(await DevelopmentReader(store.Object).FindAsync(AccountId, CourseId), Is.Null);
    }

    [Test]
    public async Task Development_CancellationDuringLookup_IsPreserved()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new Mock<IMembershipStore>();
        store.Setup(s => s.FindActiveAsync(CourseId, AccountId, cancellation.Token))
            .Returns(() =>
            {
                cancellation.Cancel();
                return ValueTask.FromResult(ReadResult<CourseMember>.Found(NewMember(MemberRole.Teacher)));
            });

        var result = DevelopmentReader(store.Object).FindAsync(AccountId, CourseId, cancellation.Token);
        await Task.WhenAny(result);

        Assert.That(result.IsCanceled, Is.True);
        store.Verify(s => s.FindActiveAsync(CourseId, AccountId, cancellation.Token), Times.Once);
    }

    [Test]
    public async Task DevelopmentHost_SeparatesTeam21StoreFromLabSource()
    {
        var store = new Mock<IMembershipStore>();
        store.Setup(s => s.FindActiveAsync(CourseId, AccountId, default))
            .ReturnsAsync(ReadResult<CourseMember>.Found(NewMember(MemberRole.Teacher)));
        store.Setup(s => s.FindActiveAsync(LabCourseId, LabTeacherId, default))
            .ReturnsAsync(ReadResult<CourseMember>.NotFound);
        using var factory = CreateDevelopmentHost("", services =>
            services.Replace(ServiceDescriptor.Singleton<IMembershipStore>(store.Object)));
        await using var scope = factory.Services.CreateAsyncScope();
        await using var otherScope = factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var reader = services.GetRequiredService<ICourseMembershipReader>();

        Assert.That(reader, Is.TypeOf<Team21CourseMembershipReader>());
        Assert.That(services.GetServices<ICourseMembershipReader>(), Is.EqualTo(new[] { reader }));
        Assert.That(otherScope.ServiceProvider.GetRequiredService<ICourseMembershipReader>(), Is.Not.SameAs(reader));
        Assert.That(await reader.FindAsync(AccountId, CourseId),
            Is.EqualTo(new CourseMembership(CourseId, CourseRole.Teacher, Active: true, CanReview: false)));
        store.Verify(s => s.FindActiveAsync(CourseId, AccountId, default), Times.Once);
        await AssertLabSourceAsync(services, reader);
    }

    [Test]
    [Category("PostgreSql")]
    public async Task DevelopmentHost_ReadsPostgreSqlMembershipAndObservesRevocation()
    {
        var connection = Environment.GetEnvironmentVariable("TEAM21_DEV_MEMBERSHIP_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection))
        {
            Assert.Ignore("Set TEAM21_DEV_MEMBERSHIP_TEST_POSTGRES to a disposable Development database.");
            return;
        }

        var target = new NpgsqlConnectionStringBuilder(connection);
        Assert.That(target.Host, Is.EqualTo("127.0.0.1"));
        Assert.That(target.Database, Does.StartWith("team21_dev_membership_"));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var ct = timeout.Token;
        using var factory = CreateDevelopmentHost(connection);
        await using var scope = factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var contexts = services.GetRequiredService<IDbContextFactory<MembershipDbContext>>();
        await using var db = await contexts.CreateDbContextAsync(ct);
        Assert.That(db.Database.GetConnectionString() == connection, Is.True);
        var teacher = NewMember(MemberRole.Teacher);
        var student = NewMember(MemberRole.Student, accountId: Guid.NewGuid());
        var suspended = NewMember(MemberRole.Student, accountId: Guid.NewGuid());
        db.CourseMembers.AddRange(teacher, student, suspended);
        db.Entry(suspended).Property(m => m.Status).CurrentValue = MemberStatus.Suspended;
        var ids = new[] { teacher.Id, student.Id, suspended.Id };

        try
        {
            await db.SaveChangesAsync(ct);
            var reader = services.GetRequiredService<ICourseMembershipReader>();
            Assert.That(await reader.FindAsync(teacher.AccountId, CourseId, ct),
                Is.EqualTo(new CourseMembership(CourseId, CourseRole.Teacher, Active: true, CanReview: false)));
            Assert.That(await reader.FindAsync(student.AccountId, CourseId, ct),
                Is.EqualTo(new CourseMembership(CourseId, CourseRole.Student, Active: true, CanReview: false)));
            Assert.That(await reader.FindAsync(student.AccountId, Guid.NewGuid(), ct), Is.Null);
            Assert.That(await reader.FindAsync(suspended.AccountId, CourseId, ct), Is.Null);

            Assert.That(student.Leave(teacher.AccountId, DateTimeOffset.UtcNow).IsSuccess, Is.True);
            await db.SaveChangesAsync(ct);
            Assert.That(await reader.FindAsync(student.AccountId, CourseId, ct), Is.Null);
            await AssertLabSourceAsync(services, reader);
        }
        finally
        {
            await db.CourseMembers.Where(m => ids.Contains(m.Id)).ExecuteDeleteAsync();
        }
    }

    private static async Task AssertLabSourceAsync(IServiceProvider services, ICourseMembershipReader team21)
    {
        var lab = services.GetRequiredService<IMembershipReader>();
        Assert.That(lab, Is.TypeOf<DevelopmentLaboratoryMembershipReader>());
        Assert.That((await lab.GetAsync(LabTeacherId, LabCourseId, default))?.Role, Is.EqualTo(AccessCourseRole.Teacher));
        Assert.That(await lab.GetAsync(AccountId, CourseId, default), Is.Null);
        Assert.That(await team21.FindAsync(LabTeacherId, LabCourseId), Is.Null);
    }

    private static WebApplicationFactory<Program> CreateDevelopmentHost(
        string connection, Action<IServiceCollection>? configure = null) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("ConnectionStrings:Membership", connection);
            builder.UseSetting("ConnectionStrings:Audit", connection);
            builder.UseSetting("ConnectionStrings:Identity", "");
            builder.UseSetting("ConnectionStrings:LabVisibility", "");
            builder.UseSetting("Team21:DemoSeed:Enabled", "false");
            builder.UseSetting("Team21:SeedTeacherDemo", "false");
            builder.ConfigureLogging(logging => logging.ClearProviders());
            if (configure is not null)
                builder.ConfigureTestServices(configure);
        });

    private static CourseMember NewMember(MemberRole role, Guid? courseId = null, Guid? accountId = null)
    {
        var enrollment = CourseMember.Enroll(courseId ?? CourseId, accountId ?? AccountId, role, LabTeacherId,
            DateTimeOffset.UtcNow);
        Assert.That(enrollment.IsSuccess, Is.True);
        return enrollment.Value!;
    }

    private static Team21CourseMembershipReader DevelopmentReader(IMembershipStore store) =>
        Team21CourseMembershipReader.ForDevelopment(store, NullLogger<Team21CourseMembershipReader>.Instance);

    private static Team21CourseMembershipReader CreateReader(IMembershipReader source) =>
        new(source, NullLogger<Team21CourseMembershipReader>.Instance);

    private static Task<CourseMembership?> ReadAsync(AccessMembership? membership) =>
        CreateReader(new TestMembershipReader((_, _, _) => ValueTask.FromResult(membership))).FindAsync(AccountId, CourseId);

    private static AccessMembership Membership(
        AccessCourseRole role = AccessCourseRole.Teacher,
        MembershipStatus status = MembershipStatus.Active) =>
        new(AccountId, CourseId, role, status, new HashSet<string> { "attempt.review" });

    private sealed class TestMembershipReader(
        Func<Guid, Guid, CancellationToken, ValueTask<AccessMembership?>> read) : IMembershipReader
    {
        public int Calls { get; private set; }

        public ValueTask<AccessMembership?> GetAsync(Guid accountId, Guid courseId, CancellationToken cancellationToken)
        {
            Calls++;
            return read(accountId, courseId, cancellationToken);
        }
    }
}
