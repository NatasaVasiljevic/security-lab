using System.Text.RegularExpressions;
using Platform.Access.Contracts;
using Platform.Access.Domain.Enums;

namespace Platform.Access.Application.Rules;

public sealed class Rule<TContext>
{
    private static readonly Regex IdPattern =
        new(@"\A[a-z0-9._:-]{1,64}\z", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private Rule(string id, ICondition<TContext> condition)
    {
        Id = id;
        Condition = condition;
    }

    public static AccessResult<Rule<TContext>> Create(string? id, ICondition<TContext>? condition)
    {
        if (id is null || !IdPattern.IsMatch(id))
        {
            return AccessResult<Rule<TContext>>.Failure(AccessErrorCode.InvalidConfiguration,
                "Rule id must match ^[a-z0-9._:-]{1,64}$.");
        }

        return condition is null
            ? AccessResult<Rule<TContext>>.Failure(AccessErrorCode.InvalidConfiguration, $"Rule '{id}' must have a condition.")
            : AccessResult<Rule<TContext>>.Success(new Rule<TContext>(id, condition));
    }

    public string Id { get; }

    public ICondition<TContext> Condition { get; }
}
