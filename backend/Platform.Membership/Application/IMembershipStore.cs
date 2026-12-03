using Platform.Audit.Contracts;
using Platform.Membership.Contracts;
using Platform.Membership.Domain;

namespace Platform.Membership.Application;

/// <summary>
/// Čuvanje članstava. Pravilo "nema duplog aktivnog upisa" čuva baza (jedinstveni indeks).
/// </summary>
public interface IMembershipStore
{
    /// <summary>
    /// Aktivno članstvo (Found), NotFound kada korisnik nije upisan, Unavailable kada baza ne radi,
    /// Failed za grešku baze koja nije nedostupnost (npr. 42703).
    /// Ne baca izuzetke (#323): pad baze je posebna vrednost, a ne "nije upisan".
    /// </summary>
    ValueTask<ReadResult<CourseMember>> FindActiveAsync(
        Guid courseId, Guid accountId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Upis članstva i audit zapisa (AUD-01, spec. 2.1) u jednoj transakciji.
    /// Ako audit zapis ne uspe, članstvo se ne upisuje. Ne baca izuzetke (#323):
    /// nedostajući ulaz i nedostupna baza vraćaju Unavailable, a greška baze koja nije
    /// nedostupnost (npr. 42703) vraća Failed.
    /// </summary>
    ValueTask<AddMemberResult> AddAsync(
        CourseMember member, AuditContext auditContext, CancellationToken cancellationToken = default);
}

public enum AddMemberResult
{
    Added,
    AlreadyActive,
    AuditUnavailable,
    CourseNotFound,
    CourseArchived,
    Unavailable,
    Failed
}
