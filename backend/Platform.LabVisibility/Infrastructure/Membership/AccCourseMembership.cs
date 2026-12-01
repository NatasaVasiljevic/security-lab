using Microsoft.Extensions.Logging;
using Platform.Access.Contracts;
using Platform.Access.Domain.Enums;
using Platform.LabVisibility.Contracts;

using AccessCourseRole = Platform.Access.Domain.Enums.CourseRole;
using LabCourseRole = Platform.LabVisibility.Contracts.CourseRole;

namespace Platform.LabVisibility.Infrastructure.Membership;

// Produkcioni izvor članstva: adapter nad ACC-02 (Platform.Access.Contracts.IMembershipReader, #172, #299).
// LabVisibility ne čuva članstvo; uloga se čita pri svakom zahtevu, pa uklonjen ili suspendovan
// član gubi pristup na sledećem zahtevu.
//
//   Active + Student → Student
//   Active + Teacher → Teacher
//   Assistant, Left, Suspended, Unknown, nepostojeće članstvo → None
//   izuzetak pri čitanju → None (fail-closed, #236)
//
// Asistent je None dok se ne definiše drugačije (#299): nema pregled nacrta ni ključ evaluatora.
public sealed class AccCourseMembership(
    IMembershipReader memberships,
    ILogger<AccCourseMembership> logger) : ICourseMembership
{
    public static readonly EventId MembershipUnavailable = new(6203, "LabVisibilityMembershipUnavailable");

    public async ValueTask<LabCourseRole> GetRoleAsync(
        Guid courseId,
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        if (courseId == Guid.Empty || userId == Guid.Empty)
            return LabCourseRole.None;

        try
        {
            var membership = await memberships.GetAsync(userId, courseId, cancellationToken);

            // Proverava da li clanstvo pripada trazenom korisniku i kursu.
            if (membership is null ||
                membership.AccountId != userId ||
                membership.CourseId != courseId)
            {
                return LabCourseRole.None;
            }

            return ToRole(membership.Role, membership.Status);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Bez teksta izuzetka i bez ID-jeva: izvor nije dostupan, odluka je odbijanje.
            logger.LogWarning(MembershipUnavailable, "Course membership source is unavailable; access is denied.");
            return LabCourseRole.None;
        }
    }

    public static LabCourseRole ToRole(AccessCourseRole? role, MembershipStatus? status) =>
        status != MembershipStatus.Active
            ? LabCourseRole.None
            : role switch
            {
                AccessCourseRole.Student => LabCourseRole.Student,
                AccessCourseRole.Teacher => LabCourseRole.Teacher,
                _ => LabCourseRole.None
            };
}
