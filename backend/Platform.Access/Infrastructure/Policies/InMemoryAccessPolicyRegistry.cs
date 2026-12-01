using Platform.Access.Domain.Enums;
using Platform.Access.Contracts;
using Platform.Access.Domain.ValueObjects;

namespace Platform.Access.Infrastructure.Policies;

public sealed class InMemoryAccessPolicyRegistry : IAccessPolicyRegistry
{
    private readonly Dictionary<string, IAccessPolicy> policies =
        new(StringComparer.Ordinal);
    private readonly object registrationLock = new();
    private bool isFrozen;

    public IReadOnlyCollection<string> RegisteredActions
    {
        get
        {
            lock (registrationLock)
            {
                return policies.Keys.ToArray();
            }
        }
    }

    public AccessResult Register(string action, IAccessPolicy? policy)
    {
        if (!ActionId.IsValid(action))
        {
            return AccessResult.Failure(AccessErrorCode.InvalidPolicy,
                $"Policy cannot be registered: invalid ActionId (length {action?.Length ?? 0}).");
        }

        if (policy is null || string.IsNullOrWhiteSpace(policy.Id) || string.IsNullOrWhiteSpace(policy.Version))
        {
            return AccessResult.Failure(AccessErrorCode.InvalidPolicy,
                $"Policy for '{action}' must declare a non-empty Id and Version.");
        }

        lock (registrationLock)
        {
            if (isFrozen)
            {
                return AccessResult.Failure(AccessErrorCode.RegistrationClosed,
                    "Access policies cannot be registered after application startup.");
            }

            if (!policies.TryAdd(action, policy))
            {
                return AccessResult.Failure(AccessErrorCode.DuplicatePolicy, $"Policy for '{action}' is already registered.");
            }
            return AccessResult.Success;
        }
    }

    internal void Freeze()
    {
        lock (registrationLock)
        {
            isFrozen = true;
        }
    }

    public bool TryGet(string action, out IAccessPolicy? policy)
    {
        if (!ActionId.IsValid(action))
        {
            policy = null;
            return false;
        }

        lock (registrationLock)
        {
            return policies.TryGetValue(action, out policy);
        }
    }
}
