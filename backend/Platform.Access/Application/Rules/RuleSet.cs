using Platform.Access.Contracts;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;

namespace Platform.Access.Application.Rules;

public sealed class RuleSet<TContext>
{
    private readonly Rule<TContext>[] requirements;
    private readonly Rule<TContext>[] prohibitions;

    private RuleSet(Rule<TContext>[] requirements, Rule<TContext>[] prohibitions)
    {
        this.requirements = requirements;
        this.prohibitions = prohibitions;
        Requirements = Array.AsReadOnly(requirements);
        Prohibitions = Array.AsReadOnly(prohibitions);
    }

    public static AccessResult<RuleSet<TContext>> Create(
        IEnumerable<Rule<TContext>>? requirements,
        IEnumerable<Rule<TContext>>? prohibitions = null,
        RuleLimits? limits = null)
    {
        limits ??= RuleLimits.Default;
        if (limits.Validate().Error is { } limitError)
        {
            return AccessResult<RuleSet<TContext>>.Failure(limitError);
        }

        if (requirements is null)
        {
            return Invalid("A rule set requires at least one requirement.");
        }

        // Read at most the configured ceiling plus one, including for lazy enumerables.
        var required = requirements.Take(limits.MaxRules + 1).ToArray();
        if (required.Length == 0)
        {
            return Invalid("A rule set must contain at least one requirement.");
        }

        var remaining = limits.MaxRules - required.Length;
        if (remaining < 0)
        {
            return Invalid($"A rule set may contain at most {limits.MaxRules} rules.");
        }

        var forbidden = prohibitions?.Take(remaining + 1).ToArray() ?? [];
        if (forbidden.Length > remaining)
        {
            return Invalid($"A rule set may contain at most {limits.MaxRules} rules.");
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        var nodes = 0;
        foreach (var rule in required.Concat(forbidden))
        {
            if (rule is null)
            {
                return Invalid("A rule set must not contain a null rule.");
            }

            if (!ids.Add(rule.Id))
            {
                return Invalid($"Rule id '{rule.Id}' is used more than once.");
            }

            var error = Measure(rule.Condition, depth: 1, ref nodes, limits);
            if (error is not null)
            {
                return Invalid(error);
            }
        }

        return AccessResult<RuleSet<TContext>>.Success(new RuleSet<TContext>(required, forbidden));
    }

    private static AccessResult<RuleSet<TContext>> Invalid(string message) =>
        AccessResult<RuleSet<TContext>>.Failure(AccessErrorCode.InvalidConfiguration, message);

    public IReadOnlyList<Rule<TContext>> Requirements { get; }

    public IReadOnlyList<Rule<TContext>> Prohibitions { get; }

    public RuleEvaluation Evaluate(TContext context)
    {
        if (context is null)
        {
            return new RuleEvaluation(PolicyOutcome.Deny, RuleFailure.InvalidInput, null, []);
        }

        string? triggered = null;
        string? unmet = null;
        string? unknown = null;
        var steps = new List<TraceStep>(requirements.Length + prohibitions.Length);

        foreach (var rule in prohibitions)
        {
            switch (TriLogic.Normalize(rule.Condition.Evaluate(context)))
            {
                case Tri.True:
                    triggered = Smallest(triggered, rule.Id);
                    steps.Add(new TraceStep(rule.Id, TraceResult.Failed));
                    break;
                case Tri.False:
                    steps.Add(new TraceStep(rule.Id, TraceResult.Passed));
                    break;
                default:
                    unknown = Smallest(unknown, rule.Id);
                    steps.Add(new TraceStep(rule.Id, TraceResult.Indeterminate));
                    break;
            }
        }

        foreach (var rule in requirements)
        {
            switch (TriLogic.Normalize(rule.Condition.Evaluate(context)))
            {
                case Tri.True:
                    steps.Add(new TraceStep(rule.Id, TraceResult.Passed));
                    break;
                case Tri.False:
                    unmet = Smallest(unmet, rule.Id);
                    steps.Add(new TraceStep(rule.Id, TraceResult.Failed));
                    break;
                default:
                    unknown = Smallest(unknown, rule.Id);
                    steps.Add(new TraceStep(rule.Id, TraceResult.Indeterminate));
                    break;
            }
        }

        steps.Sort(static (left, right) => string.CompareOrdinal(left.Id, right.Id));
        var trace = steps.AsReadOnly();

        if (triggered is not null)
        {
            return new RuleEvaluation(PolicyOutcome.Deny, RuleFailure.ProhibitionTriggered, triggered, trace);
        }

        if (unmet is not null)
        {
            return new RuleEvaluation(PolicyOutcome.Deny, RuleFailure.RequirementNotMet, unmet, trace);
        }

        if (unknown is not null)
        {
            return new RuleEvaluation(PolicyOutcome.Indeterminate, RuleFailure.MissingValue, unknown, trace);
        }

        return new RuleEvaluation(PolicyOutcome.Permit, RuleFailure.None, null, trace);
    }

    private static string? Measure(ICondition<TContext>? condition, int depth, ref int nodes, RuleLimits limits)
    {
        if (condition is null)
        {
            return "A rule condition must not contain a null condition.";
        }

        if (depth > limits.MaxDepth)
        {
            return $"A rule condition may be at most {limits.MaxDepth} levels deep.";
        }

        if (++nodes > limits.MaxNodes)
        {
            return $"A rule set may contain at most {limits.MaxNodes} condition nodes.";
        }

        if (condition.Children is not { } children)
        {
            return "A condition must expose its children (null is not allowed).";
        }

        foreach (var child in children)
        {
            var error = Measure(child, depth + 1, ref nodes, limits);
            if (error is not null)
            {
                return error;
            }
        }

        return null;
    }

    private static string Smallest(string? current, string candidate) =>
        current is null || string.CompareOrdinal(candidate, current) < 0 ? candidate : current;
}
