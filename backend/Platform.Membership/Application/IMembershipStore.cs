using Platform.Audit.Contracts;
using Platform.Membership.Domain;

namespace Platform.Membership.Application;

/// <summary>
/// Čuvanje članstava. Pravilo "nema duplog aktivnog upisa" čuva baza (jedinstveni indeks).
/// </summary>
public interface IMembershipStore
{
    /// <summary>
    /// Aktivno članstvo ili null kada korisnik nije upisan. Greška baze nije null ("nije upisan"):
    /// izuzetak biblioteke (Npgsql/EF) ide do granice pozivaoca, gde MembershipService vraća
    /// Unavailable, a Access (Tim 3) odbija pristup.
    /// </summary>
    ValueTask<CourseMember?> FindActiveAsync(
        Guid courseId, Guid accountId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Upis članstva i audit zapisa (AUD-01, spec. 2.1) u jednoj transakciji.
    /// Ako audit zapis ne uspe, članstvo se ne upisuje. Ne baca izuzetke (#323):
    /// nedostajući ulaz i nedostupna baza vraćaju Unavailable.
    /// </summary>
    ValueTask<AddMemberResult> AddAsync(
        CourseMember member, AuditContext auditContext, CancellationToken cancellationToken = default);
}

public enum AddMemberResult
{
    Added,
    AlreadyActive,
    AuditUnavailable,
    Unavailable
}