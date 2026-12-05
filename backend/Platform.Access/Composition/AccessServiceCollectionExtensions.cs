using Platform.Access.Domain.Enums;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Platform.Access.Application.Options;
using Platform.Access.Application.Services;
using Platform.Access.Contracts;
using Platform.Access.Domain.Constants;
using Platform.Access.Domain.Models;
using Platform.Access.Domain.ValueObjects;
using Platform.Access.Infrastructure.Auditing;
using Platform.Access.Infrastructure.Catalog;
using Platform.Access.Infrastructure.Membership;
using Platform.Access.Infrastructure.Policies;
using Platform.Access.Infrastructure.Resources;
using Platform.Access.Application.Rules;
using Platform.Access.Application.Snapshots;
using Platform.Access.Infrastructure.Guards;
using Platform.Access.Infrastructure.Grants;

namespace Platform.Access.Composition;

public static class AccessServiceCollectionExtensions
{
    public static IServiceCollection AddAccessAction<TPolicy>(this IServiceCollection services, ActionDefinition definition)
        where TPolicy : class, IAccessPolicy =>
        RecordFailure(services, services.TryAddAccessAction<TPolicy>(definition));

    public static AccessResult TryAddAccessAction<TPolicy>(this IServiceCollection services, ActionDefinition definition)
        where TPolicy : class, IAccessPolicy
    {
        if (!IsRegistrationOpen(services))
        {
            return RegistrationClosed();
        }

        var validation = ActionCatalogValidator.Validate(definition);
        if (validation.Error is not null)
        {
            return validation;
        }

        if (AccessActions.All.Any(action => action.Id == definition.Id) ||
            services.GetAccessPolicyRegistrations().Any(registration =>
                registration.Definition?.Id == definition.Id))
        {
            return AccessResult.Failure(AccessErrorCode.DuplicateAction, $"Action '{definition.Id}' is already registered.");
        }

        return RegisterPolicy<TPolicy>(services, definition.Id, definition);
    }

    public static IServiceCollection AddAccessPolicy<TPolicy>(this IServiceCollection services, string action)
        where TPolicy : class, IAccessPolicy =>
        RecordFailure(services, services.TryAddAccessPolicy<TPolicy>(action));

    public static AccessResult TryAddAccessPolicy<TPolicy>(this IServiceCollection services, string action)
        where TPolicy : class, IAccessPolicy
    {
        if (!IsRegistrationOpen(services))
        {
            return RegistrationClosed();
        }

        if (!ActionId.IsValid(action))
        {
            return AccessResult.Failure(AccessErrorCode.InvalidPolicy,
                $"Policy cannot be registered: invalid ActionId (length {action?.Length ?? 0}).");
        }

        var registrations = services.GetAccessPolicyRegistrations().ToArray();
        if (!AccessActions.All.Any(definition => definition.Id == action) &&
            !registrations.Any(registration => registration.Definition?.Id == action))
        {
            return AccessResult.Failure(AccessErrorCode.UnknownAction,
                $"Policy cannot be registered for unknown action '{action}'.");
        }

        if (CourseRolePolicies.All.Any(definition => definition.Action.Id == action) ||
            registrations.Any(registration => registration.Action == action))
        {
            return AccessResult.Failure(AccessErrorCode.DuplicatePolicy, $"Policy for '{action}' is already registered.");
        }

        return RegisterPolicy<TPolicy>(services, action, null);
    }

    public static IServiceCollection AddAccessControl(this IServiceCollection services)
    {
        if (!IsRegistrationOpen(services))
        {
            return services;
        }

        services.AddSingleton<AccessControlServicesRegistered>();
        services.TryAddSingleton(new AccessDecisionOptions());
        services.TryAddSingleton(new AccessConfigurationOptions
        {
            RequirePolicyCoverage = true
        });
        services.TryAddSingleton(TimeProvider.System);

        services.AddSingleton(sp => InMemoryActionCatalog.Create(
            sp.GetServices<AccessPolicyRegistration>()
                .Select(registration => registration.Definition)
                .OfType<ActionDefinition>()));
        services.AddSingleton(sp => sp.GetRequiredService<AccessResult<InMemoryActionCatalog>>().Value
            ?? new InMemoryActionCatalog());
        services.AddSingleton<IActionCatalog>(sp => sp.GetRequiredService<InMemoryActionCatalog>());
        services.TryAddSingleton<IMembershipReader, EmptyMembershipReader>();
        services.TryAddSingleton<IResourceDescriptorResolver, EmptyResourceDescriptorResolver>();
        services.AddSingleton<AccessResult<InMemoryAccessPolicyRegistry>>(BuildRegistry);
        services.AddSingleton(sp => sp.GetRequiredService<AccessResult<InMemoryAccessPolicyRegistry>>().Value
            ?? new InMemoryAccessPolicyRegistry());
        services.AddSingleton<IAccessPolicyRegistry>(sp => sp.GetRequiredService<InMemoryAccessPolicyRegistry>());
        services.TryAddSingleton<IAccessAuditWriter>(sp =>
            new LoggerAccessAuditWriter(
                sp.GetService<ILogger<LoggerAccessAuditWriter>>()
                    ?? NullLogger<LoggerAccessAuditWriter>.Instance));
        services.AddSingleton<IAccessDecision, DefaultDenyAccessDecision>();
        services.AddSingleton<AccessConfigurationStartupCheck>();
        services.AddSingleton<IHostedService>(sp => sp.GetRequiredService<AccessConfigurationStartupCheck>());
        services.TryAddSingleton<IEvaluationSnapshotLoader>(sp => new EvaluationSnapshotLoader(
            sp.GetRequiredService<IMembershipReader>(),
            sp.GetServices<IResourceAttributeResolver>(),
            new ActionScopedElevatedGrantReader(
                sp.GetRequiredService<IElevatedGrantReader>(), [AccessActions.ResultsSensitiveRead.Id]),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetService<ICourseStatusAttributeReader>()));
        services.TryAddSingleton<IElevatedGrantReader, EmptyElevatedGrantReader>();
        services.TryAddSingleton<OwnershipScopeGuard>();

        return services;
    }

    /// <summary>Validates Access configuration before the consuming host starts.</summary>
    public static AccessResult ValidateAccessConfiguration(this IServiceProvider services)
    {
        if (services?.GetService<AccessConfigurationStartupCheck>() is not { } check)
        {
            return AccessResult.Failure(AccessErrorCode.InvalidConfiguration, "Access services are missing.");
        }

        return check.Validate();
    }

    private static AccessResult<InMemoryAccessPolicyRegistry> BuildRegistry(IServiceProvider services)
    {
        var registry = new InMemoryAccessPolicyRegistry();
        var membershipReader = services.GetRequiredService<IMembershipReader>();
        var resourceResolver = services.GetRequiredService<IResourceDescriptorResolver>();

        var rulesByAction = new Dictionary<string, RuleSet<EvaluationSnapshot>>(StringComparer.Ordinal);
        foreach (var registration in services.GetServices<ContextualRuleSetRegistration>())
        {
            if (!rulesByAction.TryAdd(registration.Action, registration.Rules))
            {
                return AccessResult<InMemoryAccessPolicyRegistry>.Failure(AccessErrorCode.DuplicatePolicy,
                    "A contextual rule set was registered more than once.");
            }
        }

        var snapshotLoader = services.GetRequiredService<IEvaluationSnapshotLoader>();
        if (snapshotLoader is EvaluationSnapshotLoader { Configuration.Error: { } loaderError })
        {
            return AccessResult<InMemoryAccessPolicyRegistry>.Failure(loaderError);
        }

        var ownershipGuard = services.GetRequiredService<OwnershipScopeGuard>();

        foreach (var definition in CourseRolePolicies.All)
        {
            var action = definition.Action.Id;
            rulesByAction.TryGetValue(action, out var rules);
            var rolePolicy = new CourseRoleAccessPolicy(definition, membershipReader, resourceResolver);
            var policy = ContextualAccessPolicy.Create(action, rolePolicy, snapshotLoader, ownershipGuard, rules,
                ContextualAccessRules.RequiredActions.Contains(action), resourceResolver as IResourceDecisionScope);
            if (policy.Error is { } policyError)
            {
                return AccessResult<InMemoryAccessPolicyRegistry>.Failure(policyError);
            }

            var result = registry.Register(action, policy.Value);
            if (result.Error is { } error)
            {
                return AccessResult<InMemoryAccessPolicyRegistry>.Failure(error);
            }
        }

        foreach (var registration in services.GetServices<AccessPolicyRegistration>())
        {
            var policy = services.GetService(registration.PolicyType) as IAccessPolicy;
            var result = registry.Register(registration.Action, policy);
            if (result.Error is { } error)
            {
                return AccessResult<InMemoryAccessPolicyRegistry>.Failure(error);
            }
        }

        registry.Freeze();
        return AccessResult<InMemoryAccessPolicyRegistry>.Success(registry);
    }

    private static AccessResult RegisterPolicy<TPolicy>(
        IServiceCollection services, string action, ActionDefinition? definition)
        where TPolicy : class, IAccessPolicy
    {
        if (typeof(TPolicy).IsAbstract)
        {
            return AccessResult.Failure(AccessErrorCode.InvalidPolicy,
                $"Policy '{typeof(TPolicy).Name}' for '{action}' must be a concrete class.");
        }

        var registrations = services.Where(descriptor =>
            descriptor.ServiceType == typeof(TPolicy) && !descriptor.IsKeyedService).ToArray();

        if (registrations.Length > 1 ||
            registrations.Any(descriptor => descriptor.Lifetime != ServiceLifetime.Singleton))
        {
            return AccessResult.Failure(AccessErrorCode.InvalidPolicy,
                $"Policy '{typeof(TPolicy).Name}' for '{action}' must have exactly one singleton registration.");
        }

        if (registrations.Length == 0)
        {
            services.AddSingleton<TPolicy>();
        }

        services.AddSingleton(new AccessPolicyRegistration(action, definition, typeof(TPolicy)));
        return AccessResult.Success;
    }

    internal static IServiceCollection RecordFailure(IServiceCollection services, AccessResult result)
    {
        if (result.Error is { } error && services is { IsReadOnly: false })
        {
            services.AddSingleton(new AccessRegistrationFailure(error));
        }

        return services;
    }

    private static IEnumerable<AccessPolicyRegistration> GetAccessPolicyRegistrations(
        this IServiceCollection services) =>
        services
            .Where(descriptor => descriptor.ServiceType == typeof(AccessPolicyRegistration) && !descriptor.IsKeyedService)
            .Select(descriptor => descriptor.ImplementationInstance)
            .OfType<AccessPolicyRegistration>();

    private static bool IsRegistrationOpen(IServiceCollection services) =>
        services is { IsReadOnly: false } &&
        !services.Any(descriptor => descriptor.ServiceType == typeof(AccessControlServicesRegistered));

    private static AccessResult RegistrationClosed() =>
        AccessResult.Failure(AccessErrorCode.RegistrationClosed,
            "Register all Access actions and policies before AddAccessControl().");

    internal sealed record AccessRegistrationFailure(AccessError Error);

    internal sealed record AccessPolicyRegistration(
        string Action,
        ActionDefinition? Definition,
        Type PolicyType);

    private sealed class AccessControlServicesRegistered
    {
    }

    public static IServiceCollection AddContextualRules(
        this IServiceCollection services, string action, RuleSet<EvaluationSnapshot> rules) =>
        RecordFailure(services, services.TryAddContextualRules(action, rules));

    public static AccessResult TryAddContextualRules(
        this IServiceCollection services, string action, RuleSet<EvaluationSnapshot> rules)
    {
        var result = ValidateContextualRegistration(services, action, rules);
        if (result.Error is null)
        {
            services.AddSingleton(new ContextualRuleSetRegistration(action, rules));
        }

        return result;
    }

    private static AccessResult ValidateContextualRegistration(
        IServiceCollection services, string action, RuleSet<EvaluationSnapshot> rules)
    {
        if (!IsRegistrationOpen(services))
        {
            return RegistrationClosed();
        }

        if (!CourseRolePolicies.All.Any(definition => definition.Action.Id == action))
        {
            return AccessResult.Failure(AccessErrorCode.UnknownAction,
                "Contextual rules require a known core course action.");
        }

        if (services.Any(descriptor => !descriptor.IsKeyedService &&
            descriptor.ImplementationInstance is ContextualRuleSetRegistration registration &&
            registration.Action == action))
        {
            return AccessResult.Failure(AccessErrorCode.DuplicatePolicy,
                $"Contextual rules for '{action}' are already registered.");
        }

        return ContextualRuleIds.Validate(rules);
    }

    internal sealed record ContextualRuleSetRegistration(string Action, RuleSet<EvaluationSnapshot> Rules);

    public static IServiceCollection AddDefaultContextualRules(this IServiceCollection services) =>
        RecordFailure(services, services.TryAddDefaultContextualRules());

    public static AccessResult TryAddDefaultContextualRules(this IServiceCollection services)
    {
        if (!IsRegistrationOpen(services))
        {
            return RegistrationClosed();
        }

        var defaults = ContextualAccessRules.Create();
        if (defaults.Error is { } error)
        {
            return AccessResult.Failure(error.Code, error.Message);
        }

        var definitions = defaults.Value!;
        foreach (var (action, rules) in definitions)
        {
            var result = ValidateContextualRegistration(services, action, rules);
            if (result.Error is not null)
            {
                return result;
            }
        }

        foreach (var (action, rules) in definitions)
        {
            services.AddSingleton(new ContextualRuleSetRegistration(action, rules));
        }

        return AccessResult.Success;
    }
}
