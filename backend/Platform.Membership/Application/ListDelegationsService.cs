
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Platform.Access.Contracts;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Membership.Contracts;

namespace Platform.Membership.Application;

/// <summary>
/// ACC-07-5: pregled svih delegacija kursa (aktivne, istekle, opozvane) za nastavnika.
/// Stanje se računa po serverskom vremenu u trenutku zahteva.
/// Result pattern (#323): pad baze je Unavailable (503), a ne prazna lista.
/// </summary>
public sealed class ListDelegationsService(
    IAccessDecision accessDecision,
    IDelegationStore delegations,
    ILogger<ListDelegationsService>? logger = null)
{
    private readonly ILogger log = logger ?? NullLogger<ListDelegationsService>.Instance;

    public async ValueTask<DelegationResult> ListAsync(
        SubjectRef? caller,
        Guid courseId,
        string correlationId,
        CancellationToken cancellationToken = default)
    {
        var decision = await accessDecision.DecideAsync(
            new AccessRequest(
                caller,
                DelegationActions.Read,
                new ResourceRef(DelegationActions.CourseResourceType, courseId.ToString("D")),
                correlationId),
            cancellationToken);

        if (decision.Outcome != AccessOutcome.Allow)
        {
            return DelegationResult.Of(
                decision.DenialReason == AccessDenialReason.Unauthenticated
                    ? DelegationOutcome.Unauthenticated
                    : DelegationOutcome.Forbidden);
        }

        var list = await delegations.ListForCourseAsync(courseId, cancellationToken);
        if (!list.IsFound)
        {
            log.Log(
                list.Status == ReadStatus.Failed ? LogLevel.Error : LogLevel.Warning,
                "Delegations could not be listed: the delegation database returned {Status}. CorrelationId: {CorrelationId}",
                list.Status, correlationId);
            return DelegationResult.Of(list.Status == ReadStatus.Failed
                ? DelegationOutcome.Failed
                : DelegationOutcome.Unavailable);
        }

        return new DelegationResult(DelegationOutcome.Listed, Delegations: list.Value);
    }
}
