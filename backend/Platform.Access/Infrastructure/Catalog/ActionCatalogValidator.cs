using Platform.Access.Contracts;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Access.Domain.ValueObjects;

namespace Platform.Access.Infrastructure.Catalog;

internal static class ActionCatalogValidator
{
    public static AccessResult Validate(ActionDefinition? definition)
    {
        if (definition is null)
        {
            return AccessResult.Failure(AccessErrorCode.InvalidDefinition, "An action definition is required.");
        }

        if (!ActionId.IsValid(definition.Id))
        {
            return AccessResult.Failure(AccessErrorCode.InvalidDefinition,
                $"An action has an invalid ActionId format (length {definition.Id?.Length ?? 0}).");
        }

        if (definition.Scope == ActionScope.Unknown || !Enum.IsDefined(definition.Scope))
        {
            return AccessResult.Failure(AccessErrorCode.InvalidDefinition,
                $"Action '{definition.Id}' has an invalid scope.");
        }

        if (definition.ResourceType is not null && !ResourceType.IsValid(definition.ResourceType))
        {
            return AccessResult.Failure(AccessErrorCode.InvalidDefinition,
                $"Action '{definition.Id}' has an invalid resource type.");
        }

        if (definition.Scope == ActionScope.Course && definition.ResourceType is null)
        {
            return AccessResult.Failure(AccessErrorCode.InvalidDefinition,
                $"Course action '{definition.Id}' must declare a resource type.");
        }

        if (definition.Scope != ActionScope.Course && definition.ResourceType is not null)
        {
            return AccessResult.Failure(AccessErrorCode.InvalidDefinition,
                $"Non-course action '{definition.Id}' cannot declare a resource type.");
        }
        return AccessResult.Success;
    }

    public static AccessResult ValidateCompleteness(IEnumerable<ActionDefinition> definitions, IReadOnlySet<string> requiredIds)
    {
        var actualIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var definition in definitions)
        {
            var result = Validate(definition);
            if (result.Error is not null)
            {
                return result;
            }

            if (!actualIds.Add(definition.Id))
            {
                return AccessResult.Failure(AccessErrorCode.DuplicateAction, $"Action '{definition.Id}' is already registered.");
            }
        }

        var missingIds = requiredIds.Where(id => !actualIds.Contains(id)).ToArray();
        return missingIds.Length == 0
            ? AccessResult.Success
            : AccessResult.Failure(AccessErrorCode.InvalidDefinition,
                $"Required actions are missing from the catalog: {string.Join(", ", missingIds)}.");
    }
}
