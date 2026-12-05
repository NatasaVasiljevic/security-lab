using Platform.Api.Modules.Laboratories.Application;

namespace Platform.Api.Modules.Laboratories.Infrastructure;

public sealed class SessionAccessDecision : IAccessDecision
{
    public AccessResult Decide(IIdentityContext subject, string action, string? resourceId = null)
    {
        if (!subject.IsAuthenticated || string.IsNullOrWhiteSpace(subject.UserId))
        {
            return AccessResult.Deny(DenyReason.Unauthenticated);
        }

        if (string.IsNullOrEmpty(action) || !LabActions.All.Contains(action))
        {
            return AccessResult.Deny(DenyReason.UnknownAction);
        }

        return AccessResult.Allow();
    }
}