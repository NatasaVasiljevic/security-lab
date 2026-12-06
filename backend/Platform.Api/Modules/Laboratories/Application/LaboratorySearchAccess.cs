using System.Runtime.CompilerServices;
using Platform.Api.Modules.Laboratories.Domain;
using Platform.LabVisibility.Domain;

namespace Platform.Api.Modules.Laboratories.Application;

public sealed class LaboratorySearchAccess(
    ILaboratoryListing laboratories,
    IAccessDecision accessDecision,
    LaboratoryReadAccess readAccess)
{
    internal (LabSearchStatus Status, Guid CallerId) Authorize(IIdentityContext caller)
    {
        if (CallerId.From(caller) is not Guid callerId)
            return (LabSearchStatus.Unauthenticated, Guid.Empty);

        AccessResult decision = accessDecision.Decide(caller, LabActions.Search);
        LabSearchStatus status = decision.Allowed ? LabSearchStatus.Ok
            : decision.Reason == DenyReason.Unauthenticated ? LabSearchStatus.Unauthenticated
            : LabSearchStatus.Forbidden;
        return (status, callerId);
    }

    internal async IAsyncEnumerable<(Laboratory Laboratory, LabPublicContent? PublishedContent)> ListVisibleAsync(
        IIdentityContext caller, Guid callerId, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        foreach (Laboratory laboratory in await laboratories.ListAsync(cancellationToken))
        {
            if (cancellationToken.IsCancellationRequested)
                yield break;

            if (!accessDecision.Decide(caller, LabActions.Read, laboratory.Id.ToString()).Allowed)
                continue;

            var (allowed, published) = await readAccess.CheckAsync(laboratory, callerId, cancellationToken);
            if (allowed)
                yield return (laboratory, published);
        }
    }
}
