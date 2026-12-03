
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Platform.Access.Contracts;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Audit.Contracts;

namespace Platform.Membership.Application;

/// <summary>
/// ACC-07-5: opoziv delegacije pre isteka. Pristup prestaje na sledećem zahtevu, a zapis ostaje
/// (ko je i kada opozvao). Delegacija drugog kursa daje isti odgovor kao nepostojeća.
/// Result pattern (#323): skladište vraća Unavailable/Failed umesto izuzetka, pa servis nema try/catch.
/// </summary>
public sealed class RevokeDelegationService(
    IAccessDecision accessDecision,
    IDelegationStore delegations,
    TimeProvider clock,
    ILogger<RevokeDelegationService>? logger = null)
{
    private readonly ILogger log = logger ?? NullLogger<RevokeDelegationService>.Instance;

    public async ValueTask<DelegationResult> RevokeAsync(
        SubjectRef? caller,
        Guid courseId,
        Guid delegationId,
        string correlationId,
        CancellationToken cancellationToken = default)
    {
        var decision = await accessDecision.DecideAsync(
            new AccessRequest(
                caller,
                DelegationActions.Revoke,
                new ResourceRef(DelegationActions.CourseResourceType, courseId.ToString("D")),
                correlationId),
            cancellationToken);

        if (decision.Outcome != AccessOutcome.Allow)
        {
            return DelegationResult.Of(decision.DenialReason == AccessDenialReason.Unauthenticated
                ? DelegationOutcome.Unauthenticated
                : DelegationOutcome.Forbidden);
        }

        if (caller is null || !Guid.TryParse(caller.Id, out var actorId) || actorId == Guid.Empty)
        {
            return DelegationResult.Of(DelegationOutcome.Forbidden);
        }

        if (delegationId == Guid.Empty)
        {
            return DelegationResult.Of(DelegationOutcome.NotFound);
        }

        var result = await delegations.RevokeAsync(
            courseId,
            delegationId,
            actorId,
            clock.GetUtcNow(),
            new AuditContext(AuditActor.ForUser(actorId), correlationId),
            cancellationToken);

        if (result is RevokeDelegationResult.AuditUnavailable
            or RevokeDelegationResult.Unavailable
            or RevokeDelegationResult.Failed)
        {
            // Tehnički neuspeh se beleži sa korelacionim ID-jem, bez ID-jeva naloga (kao MembershipService).
            log.Log(
                result == RevokeDelegationResult.Failed ? LogLevel.Error : LogLevel.Warning,
                "Delegation was not revoked ({Result}). CorrelationId: {CorrelationId}", result, correlationId);
        }

        return DelegationResult.Of(result switch
        {
            RevokeDelegationResult.Revoked => DelegationOutcome.Revoked,
            RevokeDelegationResult.NotFound => DelegationOutcome.NotFound,
            RevokeDelegationResult.NotActive => DelegationOutcome.NotActive,
            RevokeDelegationResult.Failed => DelegationOutcome.Failed,
            _ => DelegationOutcome.Unavailable
        });
    }
}
