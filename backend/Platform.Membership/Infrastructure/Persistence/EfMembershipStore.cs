using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using Platform.Audit.Contracts;
using Platform.Membership.Application;
using Platform.Membership.Domain;

namespace Platform.Membership.Infrastructure.Persistence;

/// <summary>
/// Svaka operacija otvara kratak DbContext preko fabrike (bezbedno iz singleton politika).
/// Upis i audit zapis su jedna PostgreSQL transakcija (pravilo S11-06 Tima 12).
/// Result pattern (#323): AddAsync ne baca; greške baze prevodi u AddMemberResult.
/// </summary>
internal sealed class EfMembershipStore(
    IDbContextFactory<MembershipDbContext> contexts,
    ITransactionalAuditWriter audit) : IMembershipStore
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

    // Parametri mogu biti null (kao InMemoryMembershipReader.Set u ACC-05): null se odbija rezultatom.
    public async ValueTask<AddMemberResult> AddAsync(
        CourseMember? member, AuditContext? auditContext, CancellationToken cancellationToken = default)
    {
        // Bez članstva, audit konteksta ili audit događaja nema upisa: rezultat umesto izuzetka (#323).
        if (member is null || auditContext is null || MembershipAuditEvents.Enrolled(member) is not { } auditEvent)
        {
            return AddMemberResult.Unavailable;
        }

        try
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken);
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            db.CourseMembers.Add(member);
            await db.SaveChangesAsync(cancellationToken);

            var recorded = await audit.WriteAsync(
                auditEvent,
                auditContext,
                transaction.GetDbTransaction(),
                cancellationToken);

            // Nema audit zapisa -> nema upisa (izlazak bez commit-a poništava transakciju).
            if (!recorded.IsRecorded)
            {
                return AddMemberResult.AuditUnavailable;
            }

            await transaction.CommitAsync(cancellationToken);
            return AddMemberResult.Added;
        }
        catch (DbUpdateException exception) when (IsActiveMemberConflict(exception))
        {
            // Drugi zahtev je upisao istog korisnika; izlazak bez commit-a poništava transakciju.
            return AddMemberResult.AlreadyActive;
        }
        catch (Exception exception) when (IsDatabaseFailure(exception))
        {
            // Izuzetak biblioteke (baza nije dostupna, commit nije potvrđen) postaje rezultat.
            // Unavailable ne dokazuje da upis nije sačuvan, pa se ne ponavlja automatski.
            // Otkazivanje (OperationCanceledException) se ne hvata.
            return AddMemberResult.Unavailable;
        }
    }

    private static bool IsActiveMemberConflict(DbUpdateException exception) =>
        exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } postgres
        && string.Equals(postgres.ConstraintName, CourseMemberConfiguration.ActiveMemberIndexName, StringComparison.Ordinal);

    /// <summary>
    /// Greška baze, i kada je EF umota u InvalidOperationException (prolazna greška tokom
    /// SaveChanges postaje InvalidOperationException -> DbUpdateException -> NpgsqlException).
    /// Isto kao IsDatabaseFailure u Identity modulu: programska greška i otkazivanje se ne skrivaju.
    /// </summary>
    internal static bool IsDatabaseFailure(Exception exception) =>
        exception is DbException or DbUpdateException or TimeoutException
            or InvalidOperationException { InnerException: DbException or DbUpdateException or TimeoutException };
}