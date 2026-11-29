
using Platform.Access.Contracts;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Audit.Contracts;
using Platform.Membership.Contracts;
using Platform.Membership.Domain;

namespace Platform.Membership.Application;

/// <summary>
/// ACC-07-4: nastavnik kursa daje asistentu jednu radnju
/// do određenog trenutka.
/// Pravo se proverava u servisu, a aktera i vreme određuje server.
/// </summary>
public sealed class GrantDelegationService(
    IAccessDecision accessDecision,
    ICourseReader courses,
    IAccountStatusReader accounts,
    IMembershipStore members,
    IDelegationStore delegations,
    TimeProvider clock)
{
    public async ValueTask<DelegationResult> GrantAsync(
        SubjectRef? caller,
        Guid courseId,
        Guid granteeId,
        string? action,
        DateTimeOffset? expiresAt,
        string correlationId,
        CancellationToken cancellationToken = default)
    {
        // 1. Autorizacija pozivaoca (ACC-07-3).
        // Bez registrovane politike zahtev se odbija (ACC-05).
        var decision = await accessDecision.DecideAsync(
            new AccessRequest(
                caller,
                DelegationActions.Grant,
                new ResourceRef(
                    DelegationActions.CourseResourceType,
                    courseId.ToString("D")),
                correlationId),
            cancellationToken);

        if (decision.Outcome != AccessOutcome.Allow)
        {
            return DelegationResult.Of(
                decision.DenialReason == AccessDenialReason.Unauthenticated
                    ? DelegationOutcome.Unauthenticated
                    : DelegationOutcome.Forbidden);
        }

        if (caller is null
            || !Guid.TryParse(caller.Id, out var actorId)
            || actorId == Guid.Empty)
        {
            return DelegationResult.Of(DelegationOutcome.Forbidden);
        }

        // 2. Validacija ulaznih podataka nakon autorizacije.
        var now = clock.GetUtcNow();

        if (granteeId == Guid.Empty
            || granteeId == actorId
            || !DelegationActions.IsDelegable(action)
            || expiresAt is null
            || expiresAt.Value <= now
            || expiresAt.Value > now + DelegationActions.MaxDuration)
        {
            return DelegationResult.Of(DelegationOutcome.InvalidInput);
        }

        // 3. Kurs mora da postoji i ne sme biti arhiviran.
        var course = await courses.FindAsync(
            courseId,
            cancellationToken);

        if (course is null)
        {
            return DelegationResult.Of(DelegationOutcome.CourseNotFound);
        }

        if (course.IsArchived)
        {
            return DelegationResult.Of(DelegationOutcome.CourseArchived);
        }

        // 4. Primalac mora biti aktivan asistent tog kursa.
        var membership = await members.FindActiveAsync(
            courseId,
            granteeId,
            cancellationToken);

        if (membership is null || membership.Role != MemberRole.Assistant)
        {
            return DelegationResult.Of(DelegationOutcome.GranteeNotEligible);
        }

        // Nalog asistenta mora biti aktivan.
        // Isti odgovor sprečava otkrivanje statusa tuđih naloga.
        if (await accounts.GetStatusAsync(
                granteeId,
                cancellationToken) != AccountState.Active)
        {
            return DelegationResult.Of(DelegationOutcome.GranteeNotEligible);
        }

        // 5. Kreiranje delegacije sa serverskim akterom i vremenom.
        var delegation = CourseDelegation.Grant(
            courseId,
            granteeId,
            action!,
            actorId,
            now,
            expiresAt.Value);

        // Delegacija i audit zapis čuvaju se u istoj transakciji.
        var added = await delegations.AddAsync(
            delegation,
            new AuditContext(
                AuditActor.ForUser(actorId),
                correlationId),
            cancellationToken);

        return added
            ? new DelegationResult(DelegationOutcome.Granted, delegation)
            : DelegationResult.Of(DelegationOutcome.Unavailable);
    }
}
