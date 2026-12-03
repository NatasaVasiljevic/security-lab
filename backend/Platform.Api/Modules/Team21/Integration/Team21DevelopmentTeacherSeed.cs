using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Platform.Audit.Contracts;
using Platform.Identity.Enums;
using Platform.Identity.Persistence;
using Platform.Membership.Application;
using Platform.Membership.Domain;
using Platform.Membership.Infrastructure.Development;
using Platform.Membership.Infrastructure.Persistence;
using Team21.Acc.Core.Courses;
using Team21.Acc.Infrastructure.Courses.Data;
using Team21.Acc.Infrastructure.Groups.Fakes;

namespace Platform.Api.Modules.Team21.Integration;

internal sealed class Team21DevelopmentTeacherSeed(
    IServiceScopeFactory scopes,
    TimeProvider clock,
    ILogger<Team21DevelopmentTeacherSeed> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var identity = services.GetRequiredService<PlatformIdentityDbContext>();
        var courses = services.GetRequiredService<ICoursesDbContext>();
        var memberships = services.GetRequiredService<IMembershipStore>();
        var membershipContexts = services.GetRequiredService<IDbContextFactory<MembershipDbContext>>();
        var teacherId = DevelopmentMembers.Teacher;
        var adminId = DevelopmentMembers.SeedActor;
        var courseId = DemoIds.Course;

        try
        {
            var accounts = await identity.Accounts
                .Where(account => account.Status == AccountStatus.Active &&
                    ((account.Id == teacherId && account.Role == AccountRole.Teacher) ||
                     (account.Id == adminId && account.Role == AccountRole.Administrator)))
                .CountAsync(ct);
            var courseExists = await courses.Courses
                .AnyAsync(course => course.Id == courseId && course.Code == "OIB-2026"
                    && course.Status == CourseStatus.Active, ct);
            if (accounts != 2 || !courseExists)
            {
                logger.LogWarning("ACC-01 teacher demo requires the active demo accounts and OIB-2026 course.");
                return;
            }

            await using var membershipDb = await membershipContexts.CreateDbContextAsync(ct);
            // One-time fixture: keep existing roles and never restore revoked or suspended access.
            if (await membershipDb.CourseMembers.AnyAsync(
                    member => member.CourseId == courseId && member.AccountId == teacherId, ct))
                return;

            var member = CourseMember.Enroll(courseId, teacherId, MemberRole.Teacher, adminId, clock.GetUtcNow());
            if (!member.IsSuccess)
            {
                logger.LogWarning("ACC-01 teacher demo membership is invalid. Error: {Error}.", member.Error);
                return;
            }

            var context = new AuditContext(AuditActor.ForUser(adminId), "team21-teacher-demo");
            var result = await memberships.AddAsync(member.Value, context, ct);
            if (result is not (AddMemberResult.Added or AddMemberResult.AlreadyActive))
                logger.LogWarning("ACC-01 teacher demo membership was not confirmed. Status: {Status}.", result);
        }
        catch (Exception error) when (error is DbException or TimeoutException
            or InvalidOperationException { InnerException: DbException or TimeoutException })
        {
            logger.LogWarning("ACC-01 teacher demo membership source was unavailable.");
        }
    }

    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
}
