using Microsoft.Extensions.Logging;
using Platform.Access.Contracts;
using Platform.Access.Domain.Enums;
using Platform.LabVisibility.Contracts;
using Platform.LabVisibility.Domain;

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
//   izvor nedostupan → Failure(membership.unavailable) → None (fail-closed, #236)
//
// Asistent je None dok se ne definiše drugačije (#299): nema pregled nacrta ni ključ evaluatora.
public sealed class AccCourseMembership(
    IMembershipReader memberships,
    ILogger<AccCourseMembership> logger) : ICourseMembership
{
    public static readonly EventId MembershipUnavailable = new(6203, "LabVisibilityMembershipUnavailable");

    // ICourseMembership koriste i drugi moduli, pa ugovor ostaje isti: nedostupan izvor je None (odbijanje).
    public async ValueTask<LabCourseRole> GetRoleAsync(
        Guid courseId,
        Guid userId,
        CancellationToken cancellationToken = default) =>
        (await GetMembershipAsync(courseId, userId, cancellationToken)).Match(
            role => role,
            _ => LabCourseRole.None);

    // #323: isto čitanje sa jasnim ishodom. Success(None) znači „nije član“, a
    // Failure(membership.unavailable) znači „izvor članstva trenutno nije dostupan“.
    public async ValueTask<LabVisibilityResult<LabCourseRole>> GetMembershipAsync(
        Guid courseId,
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        if (courseId == Guid.Empty || userId == Guid.Empty)
            return new LabVisibilityResult<LabCourseRole>.Success(LabCourseRole.None);

        try
        {
            var membership = await memberships.GetAsync(userId, courseId, cancellationToken);

            // Proverava da li clanstvo pripada trazenom korisniku i kursu.
            if (membership is null ||
                membership.AccountId != userId ||
                membership.CourseId != courseId)
            {
                return new LabVisibilityResult<LabCourseRole>.Success(LabCourseRole.None);
            }

            return new LabVisibilityResult<LabCourseRole>.Success(ToRole(membership.Role, membership.Status));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Standardno otkazivanje pozivaoca se propagira (dozvoljeno po #323).
            throw;
        }
        catch (Exception)
        {
            // Tehnička greška zavisnosti na granici modula postaje rezultat.
            // Bez teksta izuzetka i bez ID-jeva: izvor nije dostupan, odluka je odbijanje.
            logger.LogWarning(MembershipUnavailable, "Course membership source is unavailable; access is denied.");
            return new LabVisibilityResult<LabCourseRole>.Failure(LabVisibilityErrorCodes.MembershipUnavailable);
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
