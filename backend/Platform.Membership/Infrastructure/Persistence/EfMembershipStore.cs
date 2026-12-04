using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Platform.Audit.Contracts;
using Platform.Membership.Application;
using Platform.Membership.Contracts;
using Platform.Membership.Domain;

namespace Platform.Membership.Infrastructure.Persistence;

/// <summary>
/// Svaka operacija otvara kratak DbContext preko fabrike (bezbedno iz singleton politika).
/// Upis i audit zapis su jedna PostgreSQL transakcija (pravilo S11-06 Tima 12).
/// Result pattern (#323): nijedna metoda ne baca. Svaka greška baze se ovde, na granici sa bazom,
/// prevodi u rezultat: Unavailable za nedostupnost, Failed (uz grešku u log-u) za ostalo.
/// </summary>
internal sealed class EfMembershipStore(
    IDbContextFactory<MembershipDbContext> contexts,
    ITransactionalAuditWriter audit,
    ICourseEnrollmentLock? courseLock = null,
    ILogger<EfMembershipStore>? logger = null) : IMembershipStore
{
    private readonly ILogger log = logger ?? NullLogger<EfMembershipStore>.Instance;

    public async ValueTask<ReadResult<CourseMember>> FindActiveAsync(
        Guid courseId, Guid accountId, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
            return await ValueTask.FromCanceled<ReadResult<CourseMember>>(cancellationToken);

        try
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken);
            if (string.IsNullOrWhiteSpace(db.Database.GetConnectionString()))
                return ReadResult<CourseMember>.Unavailable;

            var member = await db.CourseMembers
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    m => m.CourseId == courseId && m.AccountId == accountId && m.Status == MemberStatus.Active,
                    cancellationToken);

            return member is null
                ? ReadResult<CourseMember>.NotFound
                : ReadResult<CourseMember>.Found(member);
        }
        catch (Exception exception) when (DatabaseFailures.IsDatabaseError(exception))
        {
            if (cancellationToken.IsCancellationRequested)
                return await ValueTask.FromCanceled<ReadResult<CourseMember>>(cancellationToken);

            // Greška baze nije "nije upisan". Otkazivanje (OperationCanceledException) se ne hvata.
            return IsUnavailable(exception, "read")
                ? ReadResult<CourseMember>.Unavailable
                : ReadResult<CourseMember>.Failed;
        }
    }

    // Parametri mogu biti null (kao InMemoryMembershipReader.Set u ACC-05): null se odbija rezultatom.
    public async ValueTask<AddMemberResult> AddAsync(
        CourseMember? member, AuditContext? auditContext, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
            return await ValueTask.FromCanceled<AddMemberResult>(cancellationToken);
        // Bez članstva, audit konteksta ili audit događaja nema upisa: rezultat umesto izuzetka (#323).
        if (member is null || auditContext is null ||
            MembershipAuditEvents.Enrolled(member) is not { } auditEvent)
        {
            return AddMemberResult.Unavailable;
        }

        // Bez lock-a kursa (ICourseEnrollmentLock, ACC-01) upis se i dalje odbija, ali sa jasnim razlogom u log-u:
        // to je greška u podešavanju hosta ili testa, a ne nedostupna baza. Platform.Api lock registruje.
        if (courseLock is null)
        {
            log.LogWarning(
                "Enrollment refused: ICourseEnrollmentLock is not registered, so the course cannot be locked "
                + "against concurrent archiving. Register it in the host or pass it to EfMembershipStore.");
            return AddMemberResult.Unavailable;
        }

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
                auditEvent, auditContext, dbTransaction, cancellationToken);
            if (cancellationToken.IsCancellationRequested)
                return await ValueTask.FromCanceled<AddMemberResult>(cancellationToken);

            if (!recorded.IsRecorded)
                return AddMemberResult.AuditUnavailable;

            await transaction.CommitAsync(cancellationToken);
            return AddMemberResult.Added;
        }
        catch (DbUpdateException exception) when (IsActiveMemberConflict(exception))
        {
            if (cancellationToken.IsCancellationRequested)
                return await ValueTask.FromCanceled<AddMemberResult>(cancellationToken);

            // Drugi zahtev je upisao istog korisnika; izlazak bez commit-a poništava transakciju.
            return AddMemberResult.AlreadyActive;
        }
        catch (Exception exception) when (DatabaseFailures.IsDatabaseError(exception))
        {
            if (cancellationToken.IsCancellationRequested)
                return await ValueTask.FromCanceled<AddMemberResult>(cancellationToken);

            // Izuzetak biblioteke postaje rezultat. Unavailable (baza nije dostupna, commit nije
            // potvrđen) ne dokazuje da upis nije sačuvan, pa se ne ponavlja automatski.
            // Otkazivanje (OperationCanceledException) se ne hvata.
            return IsUnavailable(exception, "enroll")
                ? AddMemberResult.Unavailable
                : AddMemberResult.Failed;
        }
    }

    // Nedostupnost je očekivana i ne beleži se ovde (servis je beleži sa korelacionim ID-jem).
    // Ostala greška baze je defekt: beleži se tip greške, bez poruke i SQL detalja (review #441),
    // kao Team21CourseReader. Ceo trag ostaje u PostgreSQL log-u servera.
    private bool IsUnavailable(Exception exception, string operation)
    {
        if (DatabaseFailures.IsUnavailable(exception))
        {
            return true;
        }

        log.LogError(
            "Membership database error that is not an outage ({Operation}, {ErrorType}).",
            operation,
            exception.GetType().Name);
        return false;
    }

    private static bool IsActiveMemberConflict(DbUpdateException exception) =>
        exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } postgres
        && string.Equals(postgres.ConstraintName, CourseMemberConfiguration.ActiveMemberIndexName, StringComparison.Ordinal);
}
