using System.Data.Common;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Platform.Access.Contracts;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Membership.Contracts;
using Platform.Membership.Domain;
using Platform.Audit.Contracts;
namespace Platform.Membership.Application;

public sealed class MembershipService(
 IAccessDecision accessDecision,
 ICourseReader courses,
 IAccountStatusReader accounts,
 IMembershipStore store,
 TimeProvider clock,
 ILogger<MembershipService>? logger = null) : IMembershipService
{
    // Kao DefaultDenyAccessDecision (ACC-05): bez logger-a radi, ali tehnički neuspeh ne ostaje neprimećen.
    private readonly ILogger log = logger ?? NullLogger<MembershipService>.Instance;

    public async ValueTask<EnrollmentResult> EnrollStudentAsync(
    SubjectRef? caller,
    Guid courseId,
    Guid studentAccountId,
    string correlationId,
    CancellationToken cancellationToken = default)
    {
        try
        {
            return await EnrollAsync(caller, courseId, studentAccountId, correlationId, cancellationToken);
        }
        catch (Exception exception) when (IsDatabaseFailure(exception))
        {
            // Result pattern (#323): izuzetak biblioteke (baza kurseva, naloga ili članstva nije
            // dostupna) postaje rezultat na granici slučaja upotrebe, bez detalja greške (503).
            // U log ide samo tip greške i korelacioni ID, bez poruke i ID-jeva naloga.
            // Otkazivanje (OperationCanceledException) se ne hvata.
            log.LogWarning(
                "Enrollment is unavailable: a data source failed ({ErrorType}). CorrelationId: {CorrelationId}",
                exception.GetType().Name, correlationId);
            return EnrollmentResult.Of(EnrollmentOutcome.Unavailable);
        }
    }

    private async ValueTask<EnrollmentResult> EnrollAsync(
    SubjectRef? caller,
    Guid courseId,
    Guid studentAccountId,
    string correlationId,
    CancellationToken cancellationToken)
    {
        // 1. Ko sme da upisuje (ACC-02-4). Provera je ovde, u servisu, pa važi za svaki
        // put do upisa, ne samo za HTTP endpoint. Bez registrovane politike: odbijanje (ACC-05).
        var decision = await accessDecision.DecideAsync(
        new AccessRequest(
        caller,
        MembershipActions.EnrollMember,
        new ResourceRef(MembershipActions.CourseResourceType, courseId.ToString("D")),
        correlationId),
        cancellationToken);
        if (decision.Outcome != AccessOutcome.Allow)
        {
            return EnrollmentResult.Of(decision.DenialReason == AccessDenialReason.Unauthenticated
            ? EnrollmentOutcome.Unauthenticated
            : EnrollmentOutcome.Forbidden);
        }

        if (caller is null || !Guid.TryParse(caller.Id, out var actorId) || actorId == Guid.Empty)
        {
            return EnrollmentResult.Of(EnrollmentOutcome.Forbidden);
        }

        // 2. Ulaz se proverava tek posle autorizacije, da neovlašćen pozivalac ne sazna ništa.
        if (studentAccountId == Guid.Empty)
        {
            return EnrollmentResult.Of(EnrollmentOutcome.InvalidInput);
        }
        // 3. Kurs mora da postoji i da nije arhiviran (ACC-01: arhiviranje sprečava nove upise).
        var course = await courses.FindAsync(courseId, cancellationToken);
        if (course is null)
        {
            return EnrollmentResult.Of(EnrollmentOutcome.CourseNotFound);
        }
        if (course.IsArchived)
        {
            return EnrollmentResult.Of(EnrollmentOutcome.CourseArchived);
        }
        // 4. Nalog mora da postoji i da bude aktivan (IDN-03).
        var accountState = await accounts.GetStatusAsync(studentAccountId, cancellationToken);
        if (accountState is null)
        {
            return EnrollmentResult.Of(EnrollmentOutcome.AccountNotFound);
        }
        if (accountState != AccountState.Active)
        {
            return EnrollmentResult.Of(EnrollmentOutcome.AccountNotActive);
        }
        // 5. Nema duplog aktivnog upisa (ACC-02). Ova provera daje lepu poruku;
        // pravu zaštitu od dva istovremena zahteva daje jedinstveni indeks u bazi.
        if (await store.FindActiveAsync(courseId, studentAccountId, cancellationToken) is not null)
        {
            return EnrollmentResult.Of(EnrollmentOutcome.AlreadyEnrolled);
        }
        // 6. Domen ponovo proverava ulaz i vraća grešku umesto izuzetka (#323).
        var enrolled = CourseMember.Enroll(
        courseId,
        studentAccountId,
        MemberRole.Student,
        actorId,
        clock.GetUtcNow());
        if (!enrolled.IsSuccess)
        {
            return EnrollmentResult.Of(EnrollmentOutcome.InvalidInput);
        }

        var member = enrolled.Value;
        var added = await store.AddAsync(
            member,
            // Akter i korelacioni ID dolaze sa servera (AUD-04), nikad iz tela zahteva.
            new AuditContext(AuditActor.ForUser(actorId), correlationId),
            cancellationToken);

        if (added is not (AddMemberResult.Added or AddMemberResult.AlreadyActive))
        {
            // Skladište vraća rezultat bez alarma; ovde postoje radnja i korelacioni ID (Audit, STORAGE-RESULTS).
            log.LogWarning(
                "Enrollment was not saved ({Result}). CorrelationId: {CorrelationId}", added, correlationId);
        }

        return added switch
        {
            AddMemberResult.Added => EnrollmentResult.Enrolled(member),
            AddMemberResult.AlreadyActive => EnrollmentResult.Of(EnrollmentOutcome.AlreadyEnrolled),
            _ => EnrollmentResult.Of(EnrollmentOutcome.Unavailable)
        };
    }

    private static bool IsDatabaseFailure(Exception exception) =>
        exception is DbException or TimeoutException
            or InvalidOperationException { InnerException: DbException or TimeoutException };
}