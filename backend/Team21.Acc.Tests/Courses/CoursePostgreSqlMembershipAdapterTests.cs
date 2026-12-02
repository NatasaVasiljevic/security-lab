using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Platform.Access.Contracts;
using Platform.Membership.Domain;
using Platform.Membership.Infrastructure.Persistence;
using Team21.Acc.Core.Groups.Visibility;
using Team21.Acc.Core.Groups.Visibility.Interfaces;
using AccessCourseRole = Platform.Access.Domain.Enums.CourseRole;
using AccessMembershipStatus = Platform.Access.Domain.Enums.MembershipStatus;

namespace Team21.Acc.Tests.Courses;

public partial class CoursePostgreSqlTests
{
    [Test]
    [Category("PostgreSql")]
    public async Task AuthoritativeMembershipAdapterReadsCurrentAcc02Membership()
    {
        if (ReadTestConnectionString() is not { } connectionString)
            return;

        AssertNamedLoopbackDatabase(connectionString);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = timeout.Token;
        using var factory = CreateAuthorizationHost(connectionString);
        await using var scope = factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var contexts = services.GetRequiredService<IDbContextFactory<MembershipDbContext>>();
        await using var db = await contexts.CreateDbContextAsync(ct);
        Assert.That(db.Database.GetConnectionString() == connectionString, Is.True,
            "The Membership context must use the explicitly supplied disposable database.");
        await db.Database.MigrateAsync(ct);

        var courseId = Guid.NewGuid();
        var otherCourseId = Guid.NewGuid();
        var teacherId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var teacher = CourseMember.Enroll(courseId, teacherId, MemberRole.Teacher, teacherId, now);
        var student = CourseMember.Enroll(courseId, Guid.NewGuid(), MemberRole.Student, teacherId, now);
        var assistant = CourseMember.Enroll(courseId, Guid.NewGuid(), MemberRole.Assistant, teacherId, now);
        var other = CourseMember.Enroll(otherCourseId, teacherId, MemberRole.Student, teacherId, now);
        var rows = new[] { teacher, student, assistant, other };
        var ids = rows.Select(row => row.Id).ToArray();
        var source = services.GetRequiredService<IMembershipReader>();
        var adapter = services.GetRequiredService<ICourseMembershipReader>();

        try
        {
            db.CourseMembers.AddRange(rows);
            await db.SaveChangesAsync(ct);

            await AssertRoleAsync(teacher, AccessCourseRole.Teacher, CourseRole.Teacher);
            await AssertRoleAsync(student, AccessCourseRole.Student, CourseRole.Student);
            await AssertRoleAsync(assistant, AccessCourseRole.Assistant, CourseRole.Assistant);
            await AssertRoleAsync(other, AccessCourseRole.Student, CourseRole.Student);
            Assert.That(await adapter.FindAsync(student.AccountId, otherCourseId, ct), Is.Null);
            Assert.That(await adapter.FindAsync(Guid.NewGuid(), courseId, ct), Is.Null);

            teacher.Leave(teacherId, DateTimeOffset.UtcNow);
            await db.SaveChangesAsync(ct);

            Assert.That(await source.GetAsync(teacherId, courseId, ct), Is.Null);
            Assert.That(await adapter.FindAsync(teacherId, courseId, ct), Is.Null);
            await AssertRoleAsync(other, AccessCourseRole.Student, CourseRole.Student);
        }
        finally
        {
            await db.CourseMembers.Where(row => ids.Contains(row.Id)).ExecuteDeleteAsync();
        }

        async Task AssertRoleAsync(CourseMember row, AccessCourseRole sourceRole, CourseRole expectedRole)
        {
            var authoritative = await source.GetAsync(row.AccountId, row.CourseId, ct);
            Assert.That(authoritative, Is.Not.Null);
            using (Assert.EnterMultipleScope())
            {
                Assert.That(authoritative!.AccountId, Is.EqualTo(row.AccountId));
                Assert.That(authoritative.CourseId, Is.EqualTo(row.CourseId));
                Assert.That(authoritative.Role, Is.EqualTo(sourceRole));
                Assert.That(authoritative.Status, Is.EqualTo(AccessMembershipStatus.Active));
            }

            var state = await adapter.FindAsync(row.AccountId, row.CourseId, ct);
            Assert.That(state, Is.EqualTo(new CourseMembership(row.CourseId, expectedRole, Active: true, CanReview: false)));
        }
    }

    [Test]
    [Category("PostgreSql")]
    public async Task AuthoritativeMembershipAdapterDeniesWhenAcc02DatabaseIsUnavailable()
    {
        if (ReadTestConnectionString() is not { } connectionString)
            return;

        AssertNamedLoopbackDatabase(connectionString);
        var unavailable = new NpgsqlConnectionStringBuilder(connectionString)
        {
            Database = $"missing_{Guid.NewGuid():N}",
            Timeout = 5
        };
        using var factory = CreateAuthorizationHost(unavailable.ConnectionString);
        await using var scope = factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var source = services.GetRequiredService<IMembershipReader>();
        var adapter = services.GetRequiredService<ICourseMembershipReader>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var accountId = Guid.NewGuid();
        var courseId = Guid.NewGuid();

        var error = Assert.CatchAsync<Exception>(async () =>
        {
            await source.GetAsync(accountId, courseId, timeout.Token);
        });
        Assert.That(error?.GetBaseException() is PostgresException { SqlState: PostgresErrorCodes.InvalidCatalogName },
            Is.True, "The real ACC-02 source must encounter a missing PostgreSQL database.");
        Assert.That(await adapter.FindAsync(accountId, courseId, timeout.Token), Is.Null);
    }
}
