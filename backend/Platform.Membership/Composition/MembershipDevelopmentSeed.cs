using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Platform.Audit.Composition;
using Platform.Audit.Contracts;
using Platform.Membership.Application;
using Platform.Membership.Contracts;
using Platform.Membership.Domain;
using Platform.Membership.Infrastructure;
using Platform.Membership.Infrastructure.Development;
using Platform.Membership.Infrastructure.Persistence;

namespace Platform.Membership.Composition;

public static class MembershipDevelopmentSeed
{
    /// <summary>
    /// Samo za Development: primeni membership i audit migracije (upis i audit su jedna
    /// transakcija, pa audit šema mora biti u istoj bazi), pa upiši probne nastavnike.
    /// Ako baza nije podešena, samo upozori i nastavi.
    /// </summary>
    public static async Task SeedMembershipDevelopmentDataAsync(
        this IServiceProvider services,
        CancellationToken cancellationToken = default)
    {
        if (!services.GetRequiredService<IHostEnvironment>().IsDevelopment())
            return;

        var logger = services.GetRequiredService<ILoggerFactory>()
            .CreateLogger("Platform.Membership.DevelopmentSeed");
        var configuration = services.GetRequiredService<IConfiguration>();
        var migrate = configuration.GetValue("Membership:Development:MigrateOnStartup", true);
        var seed = configuration.GetValue("Membership:Development:SeedOnStartup", true);
        if (!migrate && !seed)
            return;

        var connectionString = configuration.GetConnectionString(MembershipConnection.Name);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            logger.LogWarning("ConnectionStrings:{Name} is not set; development memberships were not seeded.",
                MembershipConnection.Name);
            return;
        }

        var clock = services.GetRequiredService<TimeProvider>();
        var seedAudit = new AuditContext(AuditActor.ForUser(DevelopmentMembers.SeedActor), "membership-dev-seed");

        var contexts = services.GetRequiredService<IDbContextFactory<MembershipDbContext>>();
        try
        {
            await using (var db = await contexts.CreateDbContextAsync(cancellationToken))
            {
                if (migrate)
                    await db.Database.MigrateAsync(cancellationToken);
                else if ((await db.Database.GetPendingMigrationsAsync(cancellationToken)).Any())
                {
                    logger.LogWarning("Development memberships were not seeded because Membership has pending migrations.");
                    return;
                }
            }

            if (migrate)
                await AuditPersistenceExtensions.MigrateAuditDatabaseAsync(connectionString, cancellationToken);
            else if (await AuditPersistenceExtensions.HasPendingAuditMigrationsAsync(connectionString, cancellationToken))
            {
                logger.LogWarning("Development memberships were not seeded because Audit has pending migrations.");
                return;
            }
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested
            && DatabaseFailures.IsUnavailable(exception))
        {
            logger.LogWarning("Development memberships were not seeded because migration readiness could not be established ({ErrorType}).",
                exception.GetType().Name);
            return;
        }

        if (!seed)
            return;

        // Only this seed can authorize its fixed fixtures, including the archived demo course.
        var store = new EfMembershipStore(contexts, services.GetRequiredService<ITransactionalAuditWriter>(),
            new DevelopmentSeedCourseLock());

        foreach (var (courseId, teacherId) in DevelopmentMembers.Teachers)
        {
            var existing = await store.FindActiveAsync(courseId, teacherId, cancellationToken);
            if (existing.Status is ReadStatus.Unavailable or ReadStatus.Failed)
            {
                logger.LogWarning(
                    "Development memberships were not seeded: the membership database returned {Status}.",
                    existing.Status);
                return;
            }

            if (existing.IsFound)
            {
                continue;
            }

            // #323: upis i čuvanje vraćaju rezultat; neuspeh se samo beleži, bez izuzetka.
            var teacher = CourseMember.Enroll(courseId, teacherId, MemberRole.Teacher,
                DevelopmentMembers.SeedActor, clock.GetUtcNow());
            if (!teacher.IsSuccess)
            {
                logger.LogWarning("Development membership is invalid ({Error}).", teacher.Error);
                continue;
            }

            var added = await store.AddAsync(teacher.Value, seedAudit, cancellationToken);
            if (added is not (AddMemberResult.Added or AddMemberResult.AlreadyActive))
            {
                logger.LogWarning("Development membership was not seeded ({Result}).", added);
            }
        }
    }

    private sealed class DevelopmentSeedCourseLock : ICourseEnrollmentLock
    {
        public ValueTask<CourseEnrollmentLockResult> LockForEnrollmentAsync(
            Guid courseId, DbTransaction transaction, CancellationToken cancellationToken = default)
        {
            if (cancellationToken.IsCancellationRequested)
                return ValueTask.FromCanceled<CourseEnrollmentLockResult>(cancellationToken);

            return ValueTask.FromResult(DevelopmentMembers.Teachers.Any(teacher => teacher.CourseId == courseId)
                ? CourseEnrollmentLockResult.Open
                : CourseEnrollmentLockResult.NotFound);
        }
    }
}
