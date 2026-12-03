
using System.Collections.Frozen;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Platform.Audit.Contracts;
using Platform.Membership.Application;
using Platform.Membership.Contracts;
using Platform.Membership.Domain;

namespace Platform.Membership.Infrastructure.Persistence;

/// <summary>
/// ACC-07-2: delegacije u PostgreSQL-u. Svaka operacija otvara kratak DbContext (bezbedno
/// kao singleton). Dodela, opoziv i zapis o isteku su jedna transakcija sa audit zapisom
/// (pravilo S11-06 Tima 12). Opoziv i zapis o isteku su uslovni UPDATE nad istim kolonama
/// (RevokedAt i ExpiryRecordedAt), pa od opoziva i isteka iste delegacije uspeva tačno jedan.
/// Dodela se pod advisory lock-om proverava protiv već aktivne delegacije iste radnje.
/// Result pattern (#323, kao EfMembershipStore): nijedna metoda ne baca. Svaka greška baze se ovde,
/// na granici sa bazom, prevodi u rezultat: Unavailable za nedostupnost, Failed (u log ide samo tip
/// greške, bez poruke i SQL detalja) za ostalo. Otkazivanje (OperationCanceledException) se ne hvata.
/// </summary>
internal sealed class EfDelegationStore(
    IDbContextFactory<MembershipDbContext> contexts,
    ITransactionalAuditWriter audit,
    ILogger<EfDelegationStore>? logger = null) : IDelegationStore
{
    private readonly ILogger log = logger ?? NullLogger<EfDelegationStore>.Instance;

    public async ValueTask<ReadResult<CourseDelegation>> FindAsync(
        Guid courseId, Guid delegationId, CancellationToken cancellationToken = default)
    {
        try
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken);
            if (HasNoConnectionString(db))
            {
                return ReadResult<CourseDelegation>.Unavailable;
            }

            var delegation = await db.CourseDelegations
                .AsNoTracking()
                .SingleOrDefaultAsync(d => d.Id == delegationId && d.CourseId == courseId, cancellationToken);

            return delegation is null
                ? ReadResult<CourseDelegation>.NotFound
                : ReadResult<CourseDelegation>.Found(delegation);
        }
        catch (Exception exception) when (DatabaseFailures.IsDatabaseError(exception))
        {
            return IsUnavailable(exception, "find")
                ? ReadResult<CourseDelegation>.Unavailable
                : ReadResult<CourseDelegation>.Failed;
        }
    }

    public async ValueTask<ReadResult<IReadOnlyList<CourseDelegation>>> ListForCourseAsync(
        Guid courseId, CancellationToken cancellationToken = default)
    {
        try
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken);
            if (HasNoConnectionString(db))
            {
                return ReadResult<IReadOnlyList<CourseDelegation>>.Unavailable;
            }

            var delegations = await db.CourseDelegations
                .AsNoTracking()
                .Where(d => d.CourseId == courseId)
                .OrderByDescending(d => d.GrantedAt)
                .ToListAsync(cancellationToken);

            return ReadResult<IReadOnlyList<CourseDelegation>>.Found(delegations);
        }
        catch (Exception exception) when (DatabaseFailures.IsDatabaseError(exception))
        {
            return IsUnavailable(exception, "list")
                ? ReadResult<IReadOnlyList<CourseDelegation>>.Unavailable
                : ReadResult<IReadOnlyList<CourseDelegation>>.Failed;
        }
    }

    public async ValueTask<ReadResult<IReadOnlySet<string>>> ActiveActionsAsync(
        Guid courseId, Guid granteeId, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var utcNow = now.ToUniversalTime();
        try
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken);
            if (HasNoConnectionString(db))
            {
                return ReadResult<IReadOnlySet<string>>.Unavailable;
            }

            var actions = await db.CourseDelegations
                .AsNoTracking()
                .Where(d => d.CourseId == courseId
                            && d.GranteeId == granteeId
                            && d.GrantedAt <= utcNow
                            && d.RevokedAt == null
                            && d.ExpiryRecordedAt == null
                            && d.ExpiresAt > utcNow)
                .Select(d => d.Action)
                .Distinct()
                .ToListAsync(cancellationToken);

            return ReadResult<IReadOnlySet<string>>.Found(actions.ToFrozenSet(StringComparer.Ordinal));
        }
        catch (Exception exception) when (DatabaseFailures.IsDatabaseError(exception))
        {
            // Greška baze nije "nema delegacija": čitač članstva to beleži i ne daje delegirane radnje.
            return IsUnavailable(exception, "active-actions")
                ? ReadResult<IReadOnlySet<string>>.Unavailable
                : ReadResult<IReadOnlySet<string>>.Failed;
        }
    }

    // Parametri mogu biti null (kao EfMembershipStore.AddAsync): null se odbija rezultatom, bez ThrowIfNull.
    public async ValueTask<AddDelegationResult> AddAsync(
        CourseDelegation? delegation, AuditContext? auditContext, CancellationToken cancellationToken = default)
    {
        if (delegation is null || auditContext is null)
        {
            return AddDelegationResult.Unavailable;
        }

        try
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken);
            if (HasNoConnectionString(db))
            {
                return AddDelegationResult.Unavailable;
            }

            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

            // Ista radnja istom asistentu u istom kursu ne sme da bude aktivna dvaput: opoziv jedne
            // inače ne bi ukinuo pristup. Lock traje do kraja transakcije, pa dve istovremene dodele
            // proveru rade jedna posle druge (kao PostgresLaboratoryStore).
            await db.Database.ExecuteSqlAsync(
                $"SELECT pg_advisory_xact_lock({GrantLockKey(delegation)})", cancellationToken);

            var (courseId, granteeId, action) = (delegation.CourseId, delegation.GranteeId, delegation.Action);
            var grantedAt = delegation.GrantedAt.ToUniversalTime();
            var alreadyActive = await db.CourseDelegations
                .AsNoTracking()
                .AnyAsync(d => d.CourseId == courseId
                               && d.GranteeId == granteeId
                               && d.Action == action
                               && d.RevokedAt == null
                               && d.ExpiryRecordedAt == null
                               && d.ExpiresAt > grantedAt,
                    cancellationToken);
            if (alreadyActive)
            {
                return AddDelegationResult.AlreadyActive;
            }

            db.CourseDelegations.Add(delegation);
            await db.SaveChangesAsync(cancellationToken);

            var recorded = await audit.WriteAsync(
                DelegationAuditEvents.Granted(delegation),
                auditContext,
                transaction.GetDbTransaction(),
                cancellationToken);

            // Nema audit zapisa -> nema dodele (izlazak bez commit-a poništava transakciju).
            if (!recorded.IsRecorded)
            {
                return AddDelegationResult.AuditUnavailable;
            }

            await transaction.CommitAsync(cancellationToken);
            return AddDelegationResult.Added;
        }
        catch (Exception exception) when (DatabaseFailures.IsDatabaseError(exception))
        {
            // Unavailable (commit nije potvrđen) ne dokazuje da dodela nije sačuvana, pa se ne ponavlja automatski.
            return IsUnavailable(exception, "grant")
                ? AddDelegationResult.Unavailable
                : AddDelegationResult.Failed;
        }
    }

    public async ValueTask<RevokeDelegationResult> RevokeAsync(
        Guid courseId,
        Guid delegationId,
        Guid revokedBy,
        DateTimeOffset now,
        AuditContext? auditContext,
        CancellationToken cancellationToken = default)
    {
        if (auditContext is null)
        {
            return RevokeDelegationResult.Unavailable;
        }

        var utcNow = now.ToUniversalTime();
        try
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken);
            if (HasNoConnectionString(db))
            {
                return RevokeDelegationResult.Unavailable;
            }

            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

            var delegation = await db.CourseDelegations
                .AsNoTracking()
                .SingleOrDefaultAsync(d => d.Id == delegationId && d.CourseId == courseId, cancellationToken);
            if (delegation is null)
            {
                return RevokeDelegationResult.NotFound;
            }

            if (!delegation.IsActiveAt(utcNow))
            {
                return RevokeDelegationResult.NotActive;
            }

            // Pravila domena (ko i kada); vrednosti se upisuju uslovnim UPDATE-om ispod.
            // Bez aktera nema opoziva: nedostajući ulaz je Unavailable, bez izuzetka (#323).
            var revoked = delegation.Revoke(revokedBy, utcNow);
            if (!revoked.IsSuccess)
            {
                return revoked.Error == MemberError.NotActive
                    ? RevokeDelegationResult.NotActive
                    : RevokeDelegationResult.Unavailable;
            }

            // ExpiryRecordedAt == null: ako je pozadinski posao istek već upisao, opoziv ne uspeva,
            // i kad je utcNow pročitan pre isteka (review #441, tačka 4). Zapis o isteku traži RevokedAt == null,
            // pa u obrnutom redosledu ne uspeva on. U auditu ostaje tačno jedan od ta dva događaja.
            var changed = await db.CourseDelegations
                .Where(d => d.Id == delegationId
                            && d.CourseId == courseId
                            && d.RevokedAt == null
                            && d.ExpiryRecordedAt == null
                            && d.ExpiresAt > utcNow)
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(d => d.RevokedAt, delegation.RevokedAt)
                        .SetProperty(d => d.RevokedBy, delegation.RevokedBy),
                    cancellationToken);
            if (changed != 1)
            {
                // Drugi zahtev je u međuvremenu opozvao, istek je upravo upisan, ili je delegacija istekla.
                return RevokeDelegationResult.NotActive;
            }

            var recorded = await audit.WriteAsync(
                DelegationAuditEvents.Revoked(delegation),
                auditContext,
                transaction.GetDbTransaction(),
                cancellationToken);
            if (!recorded.IsRecorded)
            {
                return RevokeDelegationResult.AuditUnavailable;
            }

            await transaction.CommitAsync(cancellationToken);
            return RevokeDelegationResult.Revoked;
        }
        catch (Exception exception) when (DatabaseFailures.IsDatabaseError(exception))
        {
            return IsUnavailable(exception, "revoke")
                ? RevokeDelegationResult.Unavailable
                : RevokeDelegationResult.Failed;
        }
    }

    public async ValueTask<ReadResult<IReadOnlyList<CourseDelegation>>> ExpiredWithoutRecordAsync(
        DateTimeOffset now, int maxCount, CancellationToken cancellationToken = default)
    {
        var utcNow = now.ToUniversalTime();
        try
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken);
            if (HasNoConnectionString(db))
            {
                return ReadResult<IReadOnlyList<CourseDelegation>>.Unavailable;
            }

            var expired = await db.CourseDelegations
                .AsNoTracking()
                .Where(d => d.RevokedAt == null && d.ExpiryRecordedAt == null && d.ExpiresAt <= utcNow)
                .OrderBy(d => d.ExpiresAt)
                .Take(maxCount)
                .ToListAsync(cancellationToken);

            return ReadResult<IReadOnlyList<CourseDelegation>>.Found(expired);
        }
        catch (Exception exception) when (DatabaseFailures.IsDatabaseError(exception))
        {
            return IsUnavailable(exception, "expired")
                ? ReadResult<IReadOnlyList<CourseDelegation>>.Unavailable
                : ReadResult<IReadOnlyList<CourseDelegation>>.Failed;
        }
    }

    public async ValueTask<RecordExpiryResult> RecordExpiryAsync(
        Guid delegationId,
        DateTimeOffset now,
        AuditContext? auditContext,
        CancellationToken cancellationToken = default)
    {
        if (auditContext is null)
        {
            return RecordExpiryResult.Unavailable;
        }

        var utcNow = now.ToUniversalTime();
        try
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken);
            if (HasNoConnectionString(db))
            {
                return RecordExpiryResult.Unavailable;
            }

            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

            var delegation = await db.CourseDelegations
                .AsNoTracking()
                .SingleOrDefaultAsync(d => d.Id == delegationId, cancellationToken);
            if (delegation is null || delegation.StateAt(utcNow) != DelegationState.Expired)
            {
                return RecordExpiryResult.NotPending;
            }

            // Uslovni UPDATE: istek se upisuje najviše jednom, i kad dva posla rade istovremeno.
            var changed = await db.CourseDelegations
                .Where(d => d.Id == delegationId
                            && d.RevokedAt == null
                            && d.ExpiryRecordedAt == null
                            && d.ExpiresAt <= utcNow)
                .ExecuteUpdateAsync(
                    setters => setters.SetProperty(d => d.ExpiryRecordedAt, (DateTimeOffset?)utcNow),
                    cancellationToken);
            if (changed != 1)
            {
                return RecordExpiryResult.NotPending;
            }

            var recorded = await audit.WriteAsync(
                DelegationAuditEvents.Expired(delegation),
                auditContext,
                transaction.GetDbTransaction(),
                cancellationToken);
            if (!recorded.IsRecorded)
            {
                return RecordExpiryResult.AuditUnavailable;
            }

            await transaction.CommitAsync(cancellationToken);
            return RecordExpiryResult.Recorded;
        }
        catch (Exception exception) when (DatabaseFailures.IsDatabaseError(exception))
        {
            return IsUnavailable(exception, "record-expiry")
                ? RecordExpiryResult.Unavailable
                : RecordExpiryResult.Failed;
        }
    }

    // Nedostupnost je očekivana i ne beleži se ovde (servis i pozadinski posao je beleže sa svojim kontekstom).
    // Ostala greška baze je defekt: beleži se tip greške, bez poruke i SQL detalja (review #441), kao Team21CourseReader.
    private bool IsUnavailable(Exception exception, string operation)
    {
        if (DatabaseFailures.IsUnavailable(exception))
        {
            return true;
        }

        log.LogError(
            "Delegation database error that is not an outage ({Operation}, {ErrorType}).",
            operation,
            exception.GetType().Name);
        return false;
    }

    // Bez ConnectionStrings:Membership (npr. API test host) baza nije podešena: Unavailable (503) pre ikakvog
    // pristupa bazi, umesto izuzetka iz Npgsql-a (review #441; isto kao EfMembershipStore na main-u).
    private static bool HasNoConnectionString(MembershipDbContext db) =>
        string.IsNullOrWhiteSpace(db.Database.GetConnectionString());

    // Stabilan 64-bitni ključ za pg_advisory_xact_lock po (kurs, asistent, radnja). Sudar dva ključa
    // samo serijalizuje dve nevezane dodele; ne menja ishod.
    private static long GrantLockKey(CourseDelegation delegation) =>
        BitConverter.ToInt64(
            System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
                $"acc07-grant:{delegation.CourseId:D}:{delegation.GranteeId:D}:{delegation.Action}")),
            0);
}
