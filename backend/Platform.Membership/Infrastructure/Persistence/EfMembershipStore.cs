using System.Data;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using Platform.Audit.Contracts;
using Platform.Membership.Application;
using Platform.Membership.Contracts;
using Platform.Membership.Domain;

namespace Platform.Membership.Infrastructure.Persistence;

/// <summary>
/// Svaka operacija otvara kratak DbContext preko fabrike (bezbedno iz singleton politika).
/// Upis i audit zapis su jedna PostgreSQL transakcija (pravilo S11-06 Tima 12).
/// </summary>
internal sealed class EfMembershipStore(
    IDbContextFactory<MembershipDbContext> contexts,
    ITransactionalAuditWriter audit,
    ICourseEnrollmentLock? courseLock = null) : IMembershipStore
{
    public async ValueTask<CourseMember?> FindActiveAsync(
        Guid courseId, Guid accountId, CancellationToken cancellationToken = default)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        return await db.CourseMembers
            .AsNoTracking()
            .SingleOrDefaultAsync(
                m => m.CourseId == courseId && m.AccountId == accountId && m.Status == MemberStatus.Active,
                cancellationToken);
    }

    public async ValueTask<AddMemberResult> AddAsync(
        CourseMember member, AuditContext auditContext, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
            return await ValueTask.FromCanceled<AddMemberResult>(cancellationToken);
        if (member is null || auditContext is null || courseLock is null)
            return AddMemberResult.Unavailable;

        try
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken);
            if (string.IsNullOrWhiteSpace(db.Database.GetConnectionString()))
                return AddMemberResult.Unavailable;

            await using var transaction = await db.Database.BeginTransactionAsync(
                IsolationLevel.ReadCommitted, cancellationToken);
            var dbTransaction = transaction.GetDbTransaction();
            var locked = await courseLock.LockForEnrollmentAsync(member.CourseId, dbTransaction, cancellationToken);
            if (locked != CourseEnrollmentLockResult.Open)
            {
                return locked switch
                {
                    CourseEnrollmentLockResult.NotFound => AddMemberResult.CourseNotFound,
                    CourseEnrollmentLockResult.Archived => AddMemberResult.CourseArchived,
                    _ => AddMemberResult.Unavailable
                };
            }

            db.CourseMembers.Add(member);
            await db.SaveChangesAsync(cancellationToken);
            var recorded = await audit.WriteAsync(
                MembershipAuditEvents.Enrolled(member), auditContext, dbTransaction, cancellationToken);
            if (!recorded.IsRecorded)
                return AddMemberResult.AuditUnavailable;

            try
            {
                await transaction.CommitAsync(cancellationToken);
            }
            catch (InvalidOperationException)
            {
                if (cancellationToken.IsCancellationRequested)
                    return await ValueTask.FromCanceled<AddMemberResult>(cancellationToken);

                return AddMemberResult.Unavailable;
            }
            return AddMemberResult.Added;
        }
        catch (DbUpdateException exception) when (IsActiveMemberConflict(exception))
        {
            // Drugi zahtev je upisao istog korisnika; izlazak bez commit-a poništava transakciju.
            return AddMemberResult.AlreadyActive;
        }

        catch (Exception exception) when (exception is DbException or TimeoutException or DbUpdateException
            or InvalidOperationException { InnerException: DbException or TimeoutException })
        {
            if (cancellationToken.IsCancellationRequested)
                return await ValueTask.FromCanceled<AddMemberResult>(cancellationToken);

            // This includes an unconfirmed commit. Do not retry or assume it was rolled back.
            return AddMemberResult.Unavailable;
        }
    }

    private static bool IsActiveMemberConflict(DbUpdateException exception) =>
        exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } postgres
        && string.Equals(postgres.ConstraintName, CourseMemberConfiguration.ActiveMemberIndexName, StringComparison.Ordinal);
}
