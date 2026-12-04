using Platform.Audit.Contracts;
using Platform.Membership.Contracts;
using Platform.Membership.Domain;

namespace Platform.Membership.Application;

/// <summary>
/// ACC-07: čuvanje delegacija. Zapis se nikad ne briše. Dodela, opoziv i zapis o isteku
/// idu u istoj transakciji sa audit zapisom (S11-06): bez audit zapisa nema promene.
/// Result pattern (#323, kao IMembershipStore): nijedna metoda ne baca. Nedostupna baza je
/// Unavailable (503), a greška baze koja nije nedostupnost (npr. 42703) je Failed (500).
/// </summary>
public interface IDelegationStore
{
    /// <summary>Delegacija iz tog kursa (Found); NotFound ako ne postoji ili pripada drugom kursu.</summary>
    ValueTask<ReadResult<CourseDelegation>> FindAsync(
        Guid courseId, Guid delegationId, CancellationToken cancellationToken = default);

    /// <summary>Sve delegacije kursa (i istekle i opozvane), najnovije prve. Prazna lista je Found.</summary>
    ValueTask<ReadResult<IReadOnlyList<CourseDelegation>>> ListForCourseAsync(
        Guid courseId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Radnje koje korisnik u kursu ima preko delegacija koje važe u trenutku now
    /// (GrantedAt &lt;= now &lt; ExpiresAt, nije opozvana, istek nije upisan).
    /// Bez delegacija je Found sa praznim skupom; pad baze je Unavailable, a ne "nema delegacija".
    /// </summary>
    ValueTask<ReadResult<IReadOnlySet<string>>> ActiveActionsAsync(
        Guid courseId, Guid granteeId, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>
    /// Upis nove delegacije i audit zapisa u jednoj transakciji. AlreadyActive: ista radnja je istom
    /// asistentu u tom kursu već aktivna, pa se ništa ne upisuje. AuditUnavailable: audit nije
    /// sačuvan, pa nema ni upisa. Nedostajući ulaz i nedostupna baza vraćaju Unavailable.
    /// </summary>
    ValueTask<AddDelegationResult> AddAsync(
        CourseDelegation delegation, AuditContext auditContext, CancellationToken cancellationToken = default);

    /// <summary>Opoziv aktivne delegacije i audit zapis, u jednoj transakciji.</summary>
    ValueTask<RevokeDelegationResult> RevokeAsync(
        Guid courseId,
        Guid delegationId,
        Guid revokedBy,
        DateTimeOffset now,
        AuditContext auditContext,
        CancellationToken cancellationToken = default);

    /// <summary>Istekle (ne opozvane) delegacije čiji istek još nije upisan u audit.</summary>
    ValueTask<ReadResult<IReadOnlyList<CourseDelegation>>> ExpiredWithoutRecordAsync(
        DateTimeOffset now, int maxCount, CancellationToken cancellationToken = default);

    /// <summary>
    /// Upis isteka u audit, najviše jednom po delegaciji. Recorded: upisano sada. NotPending:
    /// delegacija ne postoji, nije istekla ili je istek već upisan (i kad ga je upisao drugi posao).
    /// </summary>
    ValueTask<RecordExpiryResult> RecordExpiryAsync(
        Guid delegationId,
        DateTimeOffset now,
        AuditContext auditContext,
        CancellationToken cancellationToken = default);
}

public enum AddDelegationResult
{
    Added,
    AlreadyActive,
    AuditUnavailable,
    Unavailable,
    Failed
}

public enum RevokeDelegationResult
{
    Revoked,
    NotFound,
    NotActive,
    AuditUnavailable,
    Unavailable,
    Failed
}

public enum RecordExpiryResult
{
    Recorded,
    NotPending,
    AuditUnavailable,
    Unavailable,
    Failed
}