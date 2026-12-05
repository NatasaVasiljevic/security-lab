using Platform.Access.Application.Rules;
using Platform.Access.Contracts;
using Platform.Access.Domain.Constants;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Access.Domain.ValueObjects;
using Platform.Access.Infrastructure.Guards;

namespace Platform.Access.Infrastructure.Policies;

public sealed class ContextualAccessPolicy : IOutcomeAccessPolicy
{
    private readonly IAccessPolicy rolePolicy;
    private readonly IEvaluationSnapshotLoader snapshotLoader;
    private readonly OwnershipScopeGuard ownershipGuard;
    private readonly RuleSet<EvaluationSnapshot>? rules;
    private readonly string action;
    private readonly bool requiresRules;
    private readonly IResourceDecisionScope? resourceScope;

    private ContextualAccessPolicy(
        string action,
        IAccessPolicy rolePolicy,
        IEvaluationSnapshotLoader snapshotLoader,
        OwnershipScopeGuard ownershipGuard,
        RuleSet<EvaluationSnapshot>? rules,
        bool requiresRules,
        IResourceDecisionScope? resourceScope)
    {
        this.action = action;
        this.rolePolicy = rolePolicy;
        this.snapshotLoader = snapshotLoader;
        this.ownershipGuard = ownershipGuard;
        this.rules = rules;
        this.requiresRules = requiresRules;
        this.resourceScope = resourceScope;

    }

    internal static AccessResult<ContextualAccessPolicy> Create(
        string action, IAccessPolicy rolePolicy, IEvaluationSnapshotLoader snapshotLoader,
        OwnershipScopeGuard ownershipGuard, RuleSet<EvaluationSnapshot>? rules, bool requiresRules,
        IResourceDecisionScope? resourceScope = null)
    {
        if (!ActionId.IsValid(action) || rolePolicy is null || snapshotLoader is null || ownershipGuard is null)
        {
            return AccessResult<ContextualAccessPolicy>.Failure(AccessErrorCode.InvalidConfiguration,
                "Contextual policy requires a valid action and its evaluation dependencies.");
        }

        if (rules is not null && ContextualRuleIds.Validate(rules).Error is { } error)
        {
            return AccessResult<ContextualAccessPolicy>.Failure(error);
        }

        return AccessResult<ContextualAccessPolicy>.Success(
            new ContextualAccessPolicy(action, rolePolicy, snapshotLoader, ownershipGuard, rules, requiresRules, resourceScope));
    }

    public string Id => $"contextual.{rolePolicy.Id}";

    public string Version => action == AccessActions.AttemptCreate.Id ||
        action == AccessActions.AssignmentManage.Id || action == AccessActions.LabRead.Id
        ? "v2"
        : "v1";

    internal bool HasContextualRules => rules is not null;

    public async ValueTask<bool> EvaluateAsync(
        AccessRequest request,
        CancellationToken cancellationToken = default)
    {
        var result = await EvaluateOutcomeAsync(
            request,
            cancellationToken);

        return result.Outcome == PolicyOutcome.Permit;
    }

    public async ValueTask<PolicyResult> EvaluateOutcomeAsync(
        AccessRequest request,
        CancellationToken cancellationToken)
    {
        if (request is null || cancellationToken.IsCancellationRequested)
        {
            return Deny(AccessDenialReason.PolicyError);
        }

        if (!string.Equals(request.Action, action, StringComparison.Ordinal))
        {
            return Deny(AccessDenialReason.ContextMismatch);
        }

        using var resourceDecision = resourceScope?.BeginDecision(request.Resource);

        // G6: postojeća CourseRoleAccessPolicy mora prva da odobri.
        var roleAllowed = await rolePolicy.EvaluateAsync(
            request,
            cancellationToken);

        if (!roleAllowed)
        {
            return Deny(AccessDenialReason.NotPermitted);
        }

        // Jedan snapshot po odluci.
        var loaded = await snapshotLoader.LoadAsync(
            request,
            cancellationToken);

        if (loaded.Error is not null || loaded.Value is not { } snapshot)
        {
            return Deny(AccessDenialReason.PolicyError);
        }

        // G7: vlasništvo i scope.
        var guardResult = ownershipGuard.Evaluate(
            snapshot,
            action);

        if (guardResult.Outcome != PolicyOutcome.Permit)
        {
            return guardResult;
        }

        if (action == AccessActions.LabRead.Id && snapshot.Membership?.Role == CourseRole.Student &&
            !IsPublished(snapshot.Resource))
        {
            return Deny(AccessDenialReason.NotPermitted);
        }

        if (rules is null)
        {
            return requiresRules
                ? Deny(AccessDenialReason.PolicyError)
                : guardResult;
        }

        // G8: contextual pravila.
        var ruleResult = rules.Evaluate(snapshot).ToPolicyResult();

        // Kombinovani trace mora imati jedinstvene ID-eve.
        var combinedSteps = new List<TraceStep>(
            guardResult.Trace.Steps.Count +
            ruleResult.Trace.Steps.Count);

        var ids = new HashSet<string>(StringComparer.Ordinal);

        foreach (var step in guardResult.Trace.Steps.Concat(ruleResult.Trace.Steps))
        {
            if (!ids.Add(step.Id))
            {
                return Deny(AccessDenialReason.PolicyError);
            }

            combinedSteps.Add(step);
        }

        return new PolicyResult(
            ruleResult.Outcome,
            ruleResult.Reason,
            new DecisionTrace(combinedSteps.AsReadOnly()));
    }

    private static bool IsPublished(ResourceDescriptor? resource) =>
        resource?.Attributes is { } attributes &&
        attributes.TryGetValue(ResourceAttributeKeys.LaboratoryPublished, out var published) &&
        published is { IsPresent: true, Value: true };

    private static PolicyResult Deny(AccessDenialReason reason) =>
        new(
            PolicyOutcome.Deny,
            reason,
            new DecisionTrace(Array.Empty<TraceStep>()));
}
