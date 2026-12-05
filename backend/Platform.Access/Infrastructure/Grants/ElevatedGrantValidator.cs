using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;

namespace Platform.Access.Infrastructure.Grants;

public sealed class ElevatedGrantValidator : IElevatedGrantValidator
{
    public bool IsValid(
        ElevatedGrant grant,
        Guid holderId,
        string action,
        ResourceDescriptor resource,
        DateTimeOffset now)
    {
        return grant is not null && resource is not null && !grant.Revoked
            && grant.Id != Guid.Empty
            && grant.HolderId == holderId
            && grant.IssuerId != Guid.Empty
            && grant.IssuerId != holderId
            && string.Equals(grant.Action, action, StringComparison.Ordinal)
            && IsValidReason(grant.Reason)
            && grant.NotBefore <= now
            && now < grant.ExpiresAt
            && grant.Scope is { } scope
            && CoversResource(scope, resource);
    }

    private static bool IsValidReason(string? reason) =>
        !string.IsNullOrWhiteSpace(reason)
        && reason.Length <= 200
        && !reason.Any(char.IsControl);

    private static bool CoversResource(GrantScope scope, ResourceDescriptor resource) =>
        scope.Kind switch
        {
            GrantScopeKind.Resource => string.Equals(scope.Id, resource.Id, StringComparison.Ordinal),
            GrantScopeKind.Course => resource.CourseId is { } courseId
                && courseId != Guid.Empty
                && Guid.TryParseExact(scope.Id, "D", out var scopeCourseId)
                && scopeCourseId == courseId,
            _ => false
        };
}
