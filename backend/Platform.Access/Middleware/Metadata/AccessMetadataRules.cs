using Platform.Access.Domain.Enums;
using Platform.Access.Contracts;
using Platform.Access.Domain.ValueObjects;

namespace Platform.Access.Middleware;

internal static class AccessMetadataRules
{
    public static AccessResult Validate(IAccessRequirementMetadata requirement)
    {
        if (!ActionId.IsValid(requirement.Action))
        {
            return AccessResult.Failure(AccessErrorCode.InvalidEndpoint, "An endpoint declares an invalid access action.");
        }

        if (requirement.ResourceType is null && requirement.IdRouteParam is null)
        {
            return AccessResult.Success;
        }

        return ResourceType.IsValid(requirement.ResourceType) && !string.IsNullOrWhiteSpace(requirement.IdRouteParam)
            ? AccessResult.Success
            : AccessResult.Failure(AccessErrorCode.InvalidEndpoint,
                "An endpoint must declare a valid resource type and route parameter together.");
    }

    public static bool TryNormalizeResourceId(string? raw, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrEmpty(raw) || raw.Length > 64) return false;
        if (!Guid.TryParse(raw, out var guid) || guid == Guid.Empty) return false;

        normalized = guid.ToString("D");
        return true;
    }
}
