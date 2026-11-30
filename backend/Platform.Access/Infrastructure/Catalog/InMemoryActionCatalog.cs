using Platform.Access.Contracts;
using Platform.Access.Domain.Constants;
using Platform.Access.Domain.ValueObjects;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;

namespace Platform.Access.Infrastructure.Catalog;

public sealed class InMemoryActionCatalog : IActionCatalog
{
    private readonly Dictionary<string, ActionDefinition> actions =
        new(StringComparer.Ordinal);
    private readonly object registrationLock = new();
    private bool isFrozen;
    private IReadOnlyCollection<ActionDefinition>? frozenDefinitions;

    public InMemoryActionCatalog() : this(AccessActions.All)
    {
    }

    private InMemoryActionCatalog(IEnumerable<ActionDefinition> definitions)
    {
        foreach (var definition in definitions)
        {
            actions.TryAdd(definition.Id, definition);
        }
    }

    public static AccessResult<InMemoryActionCatalog> Create(IEnumerable<ActionDefinition>? additionalDefinitions = null)
    {
        var definitions = AccessActions.All.Concat(additionalDefinitions ?? []).ToArray();
        var validation = ActionCatalogValidator.ValidateCompleteness(definitions, AccessActions.RequiredIds);
        if (validation.Error is { } error)
        {
            return AccessResult<InMemoryActionCatalog>.Failure(error);
        }

        var catalog = new InMemoryActionCatalog(definitions);
        catalog.Freeze();
        return AccessResult<InMemoryActionCatalog>.Success(catalog);
    }

    public IReadOnlyCollection<ActionDefinition> Definitions
    {
        get
        {
            lock (registrationLock)
            {
                return frozenDefinitions ?? actions.Values.ToArray();
            }
        }
    }

    public AccessResult Register(string action) =>
        Register(new ActionDefinition(action, ActionScope.Authenticated, null, false));

    public AccessResult Register(ActionDefinition definition)
    {
        var validation = ActionCatalogValidator.Validate(definition);
        if (validation.Error is not null)
        {
            return validation;
        }

        lock (registrationLock)
        {
            if (isFrozen)
            {
                return AccessResult.Failure(AccessErrorCode.RegistrationClosed,
                    "Access actions cannot be registered after application startup.");
            }

            if (!actions.TryAdd(definition.Id, definition))
            {
                return AccessResult.Failure(AccessErrorCode.DuplicateAction, $"Action '{definition.Id}' is already registered.");
            }

            return AccessResult.Success;
        }
    }

    internal void Freeze()
    {
        lock (registrationLock)
        {
            if (isFrozen)
            {
                return;
            }

            frozenDefinitions = Array.AsReadOnly(actions.Values.ToArray());
            isFrozen = true;
        }
    }

    public bool Contains(string action) =>
        TryGet(action, out _);

    public bool TryGet(string action, out ActionDefinition? definition)
    {
        if (!ActionId.IsValid(action))
        {
            definition = null;
            return false;
        }

        lock (registrationLock)
        {
            return actions.TryGetValue(action, out definition);
        }
    }
}
