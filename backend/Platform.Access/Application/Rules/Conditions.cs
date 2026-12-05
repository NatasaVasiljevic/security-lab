using Platform.Access.Contracts;
using Platform.Access.Domain.Enums;

namespace Platform.Access.Application.Rules;

public sealed class AllOfCondition<TContext> : ICondition<TContext>
{
    private AllOfCondition(IReadOnlyList<ICondition<TContext>> children) => Children = children;

    public static AccessResult<ICondition<TContext>> Create(IEnumerable<ICondition<TContext>>? children) =>
        ConditionChildren.Create(children, nameof(AllOfCondition<TContext>), copy => new AllOfCondition<TContext>(copy));

    public IReadOnlyList<ICondition<TContext>> Children { get; }

    public Tri Evaluate(TContext context)
    {
        var unknown = false;
        foreach (var child in Children)
        {
            var result = TriLogic.Normalize(child.Evaluate(context));
            if (result == Tri.False)
            {
                return Tri.False;
            }

            unknown |= result == Tri.Unknown;
        }

        return unknown ? Tri.Unknown : Tri.True;
    }
}

public sealed class AnyOfCondition<TContext> : ICondition<TContext>
{
    private AnyOfCondition(IReadOnlyList<ICondition<TContext>> children) => Children = children;

    public static AccessResult<ICondition<TContext>> Create(IEnumerable<ICondition<TContext>>? children) =>
        ConditionChildren.Create(children, nameof(AnyOfCondition<TContext>), copy => new AnyOfCondition<TContext>(copy));

    public IReadOnlyList<ICondition<TContext>> Children { get; }

    public Tri Evaluate(TContext context)
    {
        var unknown = false;
        foreach (var child in Children)
        {
            var result = TriLogic.Normalize(child.Evaluate(context));
            if (result == Tri.True)
            {
                return Tri.True;
            }

            unknown |= result == Tri.Unknown;
        }

        return unknown ? Tri.Unknown : Tri.False;
    }
}

public sealed class NotCondition<TContext> : ICondition<TContext>
{
    private readonly ICondition<TContext> inner;

    private NotCondition(ICondition<TContext> inner) => this.inner = inner;

    public static AccessResult<ICondition<TContext>> Create(ICondition<TContext>? inner) =>
        inner is null
            ? AccessResult<ICondition<TContext>>.Failure(AccessErrorCode.InvalidConfiguration, "Not requires a child.")
            : AccessResult<ICondition<TContext>>.Success(new NotCondition<TContext>(inner));

    public IReadOnlyList<ICondition<TContext>> Children => [inner];

    public Tri Evaluate(TContext context) => TriLogic.Not(inner.Evaluate(context));
}

public static class Conditions
{
    public static AccessResult<ICondition<TContext>> AllOf<TContext>(params ICondition<TContext>[] children) =>
        AllOfCondition<TContext>.Create(children);

    public static AccessResult<ICondition<TContext>> AnyOf<TContext>(params ICondition<TContext>[] children) =>
        AnyOfCondition<TContext>.Create(children);

    public static AccessResult<ICondition<TContext>> Not<TContext>(ICondition<TContext> inner) =>
        NotCondition<TContext>.Create(inner);
}

internal static class ConditionChildren
{
    public static AccessResult<ICondition<TContext>> Create<TContext>(
        IEnumerable<ICondition<TContext>>? children, string owner,
        Func<IReadOnlyList<ICondition<TContext>>, ICondition<TContext>> create)
    {
        if (children is null)
        {
            return AccessResult<ICondition<TContext>>.Failure(AccessErrorCode.InvalidConfiguration,
                $"{owner} requires children.");
        }

        var copy = children.ToArray();
        if (copy.Length == 0 || copy.Any(child => child is null))
        {
            return AccessResult<ICondition<TContext>>.Failure(AccessErrorCode.InvalidConfiguration,
                $"{owner} must contain at least one condition and must not contain null.");
        }

        return AccessResult<ICondition<TContext>>.Success(create(Array.AsReadOnly(copy)));
    }
}
