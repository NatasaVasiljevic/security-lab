using System.Collections.Frozen;
using Platform.Access.Contracts;
using Platform.Access.Domain.Models;
using Platform.Membership.Application;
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
/// Nas kod ne baca (#323). Greska baze ostaje izuzetak biblioteke: ugovor IMembershipReader nema
/// vrednost za "nedostupno", a null znaci "nije upisan". Access (AccessOperation), ACC-04
/// (SharedMembershipAdapter) i LabVisibility (AccCourseMembership) je hvataju i odbijaju pristup.
/// </summary>
internal sealed class StoreMembershipReader(IMembershipStore store) : IMembershipReader
{
    public async ValueTask<CourseMembership?> GetAsync(
        Guid accountId,
        Guid courseId,
        CancellationToken cancellationToken = default)
    {
        var member = await store.FindActiveAsync(courseId, accountId, cancellationToken);

        // Nije upisan, ispisan ili nepoznata uloga -> nema clanstva, pa Tim 3 odbija (fail-closed).
        if (member is null || ToAccessRole(member.Role) is not { } role)
        {
            return null;
        }

        return new CourseMembership(
            member.AccountId,
            member.CourseId,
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