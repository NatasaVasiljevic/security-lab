
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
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
/// Result pattern (#323): kurs, nalog i članstvo se čitaju kao ReadResult (ACC-02). Pad baze je
/// Unavailable (503), ostala greška izvora Failed (500), pa servis nema try/catch.
/// </summary>
public sealed class GrantDelegationService(
    IAccessDecision accessDecision,
    ICourseReader courses,
    IAccountStatusReader accounts,
    IMembershipStore members,
    IDelegationStore delegations,
    TimeProvider clock,
    ILogger<GrantDelegationService>? logger = null)
{
    // Kao MembershipService (ACC-02): bez logger-a radi, ali tehnički neuspeh ne ostaje neprimećen.
    private readonly ILogger log = logger ?? NullLogger<GrantDelegationService>.Instance;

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

        if (course.Status is ReadStatus.Unavailable or ReadStatus.Failed)
        {
            return SourceProblem(course.Status, "course", correlationId);
        }

        if (!course.IsFound)
        {
            return DelegationResult.Of(DelegationOutcome.CourseNotFound);
        }

        if (course.Value.IsArchived)
        {
            return DelegationResult.Of(DelegationOutcome.CourseArchived);
        }

        // 4. Primalac mora biti aktivan asistent tog kursa.
        var membership = await members.FindActiveAsync(
            courseId,
            granteeId,
            cancellationToken);

        if (membership.Status is ReadStatus.Unavailable or ReadStatus.Failed)
        {
            return SourceProblem(membership.Status, "membership", correlationId);
        }

        if (!membership.IsFound || membership.Value.Role != MemberRole.Assistant)
        {
            return DelegationResult.Of(DelegationOutcome.GranteeNotEligible);
        }

        // Nalog asistenta mora biti aktivan.
        // Isti odgovor sprečava otkrivanje statusa tuđih naloga.
        var account = await accounts.GetStatusAsync(
            granteeId,
            cancellationToken);

        if (account.Status is ReadStatus.Unavailable or ReadStatus.Failed)
        {
            return SourceProblem(account.Status, "account", correlationId);
        }

        if (!account.IsFound || account.Value != AccountState.Active)
        {
            return DelegationResult.Of(DelegationOutcome.GranteeNotEligible);
        }

        // 5. Kreiranje delegacije sa serverskim akterom i vremenom.
        // Domen ponovo proverava ulaz i vraća grešku umesto izuzetka (#323).
        var granted = CourseDelegation.Grant(
            courseId,
            granteeId,
            action,
            actorId,
            now,
            expiresAt.Value);

        if (!granted.IsSuccess)
        {
            return DelegationResult.Of(DelegationOutcome.InvalidInput);
        }

        var delegation = granted.Value;

        // Delegacija i audit zapis čuvaju se u istoj transakciji.
        var added = await delegations.AddAsync(
            delegation,
            new AuditContext(
                AuditActor.ForUser(actorId),
                correlationId),
            cancellationToken);

        // AlreadyActive je poslovni ishod (409), ne tehnički problem, pa se ne beleži kao upozorenje.
        if (added is not (AddDelegationResult.Added or AddDelegationResult.AlreadyActive))
        {
            // Skladište vraća rezultat bez alarma; ovde postoje radnja i korelacioni ID (kao MembershipService).
            log.LogWarning(
                "Delegation was not saved ({Result}). CorrelationId: {CorrelationId}", added, correlationId);
        }

        return added switch
        {
            AddDelegationResult.Added => new DelegationResult(DelegationOutcome.Granted, delegation),
            AddDelegationResult.AlreadyActive => DelegationResult.Of(DelegationOutcome.AlreadyActive),
            AddDelegationResult.Failed => DelegationResult.Of(DelegationOutcome.Failed),
            _ => DelegationResult.Of(DelegationOutcome.Unavailable)
        };
    }

    // Izvor podataka nije dostupan (503) ili je vratio grešku koja nije nedostupnost (500).
    // Odgovor je bez detalja; u log idu samo naziv izvora i korelacioni ID, bez ID-jeva naloga (kao ACC-02).
    private DelegationResult SourceProblem(ReadStatus status, string source, string correlationId)
    {
        if (status == ReadStatus.Unavailable)
        {
            log.LogWarning(
                "Delegation grant is unavailable: the {Source} source could not be read. CorrelationId: {CorrelationId}",
                source, correlationId);
            return DelegationResult.Of(DelegationOutcome.Unavailable);
        }

        log.LogError(
            "Delegation grant failed: the {Source} source returned an error. CorrelationId: {CorrelationId}",
            source, correlationId);
        return DelegationResult.Of(DelegationOutcome.Failed);
    }
}
