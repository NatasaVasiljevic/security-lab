using System.Collections.Frozen;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Platform.Access.Contracts;
using Platform.Access.Domain.Models;
using Platform.Membership.Application;
using Platform.Membership.Contracts;
using Platform.Membership.Domain;
using AccessCourseRole = Platform.Access.Domain.Enums.CourseRole;
using AccessMembershipStatus = Platform.Access.Domain.Enums.MembershipStatus;

namespace Platform.Membership.Infrastructure.AccessControl;

/// <summary>
/// ACC-02-5: nasa implementacija IMembershipReader (ugovor Tima 3, ACC-05).
/// Provera pristupa (npr. lab.read) pita ovde da li je korisnik upisan u kurs.
/// Cita se iz baze pri svakom pozivu, bez kesa, pa ispis vazi vec na sledecem zahtevu.
/// Ne drzi DbContext: IMembershipStore (EfMembershipStore) za svaki poziv otvara
/// kratak kontekst preko IDbContextFactory, pa je bezbedan kao singleton.
/// Nas kod ne baca (#323). Ugovor IMembershipReader (Tim 3) nema vrednost za "nedostupno", pa se
/// nedostupna baza vraca kao null (odbijanje, fail-closed), uz upozorenje u log-u koje je razlikuje
/// od "nije upisan". Svi potrosaci (Access, ACC-04 SharedMembershipAdapter, LabVisibility
/// AccCourseMembership) za null odbijaju pristup, isto kao ranije za gresku baze.
/// </summary>
internal sealed class StoreMembershipReader(
    IMembershipStore store,
    ILogger<StoreMembershipReader>? logger = null) : IMembershipReader
{
    private readonly ILogger log = logger ?? NullLogger<StoreMembershipReader>.Instance;

    public async ValueTask<CourseMembership?> GetAsync(
        Guid accountId,
        Guid courseId,
        CancellationToken cancellationToken = default)
    {
        var member = await store.FindActiveAsync(courseId, accountId, cancellationToken);

        if (member.Status is ReadStatus.Unavailable or ReadStatus.Failed)
        {
            // Bez ID-jeva naloga i kursa u log-u.
            log.Log(
                member.Status == ReadStatus.Unavailable ? LogLevel.Warning : LogLevel.Error,
                "Course membership could not be read: the membership database returned {Status}. Access is denied.",
                member.Status);
            return null;
        }

        // Nije upisan, ispisan ili nepoznata uloga -> nema clanstva, pa Tim 3 odbija (fail-closed).
        if (!member.IsFound || ToAccessRole(member.Value.Role) is not { } role)
        {
            return null;
        }

        return new CourseMembership(
            member.Value.AccountId,
            member.Value.CourseId,
            role,
            AccessMembershipStatus.Active,
            // ACC-07 (Sprint 2): ovde idu delegirane radnje kojima rok nije istekao.
            FrozenSet<string>.Empty);
    }

    private static AccessCourseRole? ToAccessRole(MemberRole role) => role switch
    {
        MemberRole.Student => AccessCourseRole.Student,
        MemberRole.Teacher => AccessCourseRole.Teacher,
        MemberRole.Assistant => AccessCourseRole.Assistant,
        _ => null
    };
}