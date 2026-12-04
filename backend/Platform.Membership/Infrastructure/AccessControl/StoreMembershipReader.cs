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
/// ACC-02-5 / ACC-07-7: nasa implementacija IMembershipReader (ugovor Tima 3, ACC-05).
/// Provera pristupa (npr. lab.read) pita ovde da li je korisnik upisan u kurs i koje
/// delegirane radnje ima. Cita se iz baze pri svakom pozivu, bez kesa, po serverskom vremenu:
/// ispis, opoziv i istek delegacije vaze vec na sledecem zahtevu.
/// Ne drzi DbContext (skladista otvaraju kratak kontekst), pa je bezbedan kao singleton.
/// Nas kod ne baca (#323). Ugovor IMembershipReader (Tim 3) nema vrednost za "nedostupno", pa se
/// nedostupna baza vraca kao null (odbijanje, fail-closed), uz upozorenje u log-u koje je razlikuje
/// od "nije upisan". Svi potrosaci (Access, ACC-04 SharedMembershipAdapter, LabVisibility
/// AccCourseMembership) za null odbijaju pristup, isto kao ranije za gresku baze.
/// Ako ne radi samo citanje delegacija, clanstvo se vraca bez delegiranih radnji: asistent zadrzava
/// svoju ulogu, a delegirana radnja se odbija (fail-closed), uz upozorenje u log-u.
/// </summary>
internal sealed class StoreMembershipReader(
    IMembershipStore store,
    IDelegationStore delegations,
    TimeProvider clock,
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

        // ACC-07: Access daje delegirane radnje samo asistentu, pa se samo za njega i citaju.
        // Vreme je serversko (TimeProvider), a ne vreme koje salje klijent.
        IReadOnlySet<string> delegated = FrozenSet<string>.Empty;
        if (member.Value.Role == MemberRole.Assistant)
        {
            var active = await delegations.ActiveActionsAsync(
                courseId, accountId, clock.GetUtcNow(), cancellationToken);
            if (active.IsFound)
            {
                delegated = active.Value;
            }
            else
            {
                // Pad baze delegacija nije "nema delegacija": beleži se, a delegirane radnje se ne daju (#323).
                log.Log(
                    active.Status == ReadStatus.Failed ? LogLevel.Error : LogLevel.Warning,
                    "Delegated actions could not be read: the delegation database returned {Status}. Delegated access is denied.",
                    active.Status);
            }
        }

        return new CourseMembership(
            member.Value.AccountId,
            member.Value.CourseId,
            role,
            AccessMembershipStatus.Active,
            delegated);
    }

    private static AccessCourseRole? ToAccessRole(MemberRole role) => role switch
    {
        MemberRole.Student => AccessCourseRole.Student,
        MemberRole.Teacher => AccessCourseRole.Teacher,
        MemberRole.Assistant => AccessCourseRole.Assistant,
        _ => null
    };
}
