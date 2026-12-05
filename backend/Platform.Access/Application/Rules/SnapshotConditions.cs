using System.Text.RegularExpressions;
using Platform.Access.Contracts;
using Platform.Access.Domain.Constants;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;

namespace Platform.Access.Application.Rules;

internal static class SnapshotAttributes
{
    public const int MaxNameLength = 64;
    public const int MaxAllowedValues = 64;

    private static readonly Regex NamePattern =
        new(@"\A[A-Za-z][A-Za-z0-9_.]{0,63}\z", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static bool IsValidName(string? name) =>
        name is { Length: > 0 and <= MaxNameLength } && NamePattern.IsMatch(name);

    public static object? Read(EvaluationSnapshot snapshot, string name)
    {
        var attributes = snapshot.Resource?.Attributes;
        return attributes is not null && attributes.TryGetValue(name, out var attribute) && attribute.IsPresent
            ? attribute.Value
            : null;
    }
}

public static class SnapshotConditions
{
    public static AccessResult<ICondition<EvaluationSnapshot>> AttrEquals(string attribute, object? expected)
    {
        if (!ValueComparison.IsSupportedConstant(expected))
        {
            return Invalid("AttrEquals requires a non-null constant of a supported type.");
        }

        return Attribute(attribute, (snapshot, name) =>
            ValueComparison.AreEqual(SnapshotAttributes.Read(snapshot, name), expected));
    }

    public static AccessResult<ICondition<EvaluationSnapshot>> AttrIn(string attribute, params object?[]? allowed)
    {
        if (allowed is not { Length: > 0 and <= SnapshotAttributes.MaxAllowedValues })
        {
            return Invalid("AttrIn requires between 1 and 64 non-null supported constants.");
        }

        var copy = (object?[])allowed.Clone();
        if (copy.Any(value => !ValueComparison.IsSupportedConstant(value)))
        {
            return Invalid("AttrIn requires non-null supported constants.");
        }

        return Attribute(attribute, (snapshot, name) =>
            ValueComparison.IsIn(SnapshotAttributes.Read(snapshot, name), copy));
    }

    public static AccessResult<ICondition<EvaluationSnapshot>> StatusIn(params string?[]? allowedStatuses)
    {
        if (allowedStatuses is not { Length: > 0 and <= SnapshotAttributes.MaxAllowedValues })
        {
            return Invalid("StatusIn requires between 1 and 64 non-empty statuses.");
        }

        var copy = (string?[])allowedStatuses.Clone();
        if (copy.Any(string.IsNullOrEmpty))
        {
            return Invalid("StatusIn requires non-empty statuses.");
        }

        return Create(snapshot => ValueComparison.IsIn(snapshot.Resource?.Status, copy));
    }

    public static AccessResult<ICondition<EvaluationSnapshot>> AttributePresent(string attribute) =>
        Attribute(attribute, (snapshot, name) => snapshot.Resource?.Attributes is null
            ? Tri.Unknown
            : SnapshotAttributes.Read(snapshot, name) is null ? Tri.False : Tri.True);

    public static AccessResult<ICondition<EvaluationSnapshot>> NowBefore(string attribute) =>
        TimeCondition(attribute, ValueComparison.IsBefore);

    public static AccessResult<ICondition<EvaluationSnapshot>> NowAtOrBefore(string attribute) =>
        TimeCondition(attribute, ValueComparison.IsAtOrBefore);

    internal static AccessResult<ICondition<EvaluationSnapshot>> CanStartWithinAssignmentDeadline() =>
        Create(snapshot =>
        {
            if (SnapshotAttributes.Read(snapshot, ResourceAttributeKeys.DueAtUtc) is not DateTimeOffset dueAt)
            {
                return Tri.Unknown;
            }

            return SnapshotAttributes.Read(snapshot, ResourceAttributeKeys.AllowStartAfterDeadline) switch
            {
                true => Tri.True,
                null or false => ValueComparison.IsAtOrBefore(snapshot.Now, dueAt),
                _ => Tri.Unknown
            };
        });

    internal static AccessResult<ICondition<EvaluationSnapshot>> AssignmentHasAttemptsRemaining() =>
        Create(snapshot =>
        {
            var used = SnapshotAttributes.Read(snapshot, ResourceAttributeKeys.AttemptsUsed);
            var limit = SnapshotAttributes.Read(snapshot, ResourceAttributeKeys.MaxAttempts);
            return (used, limit) switch
            {
                (int attemptsUsed, int maxAttempts) => attemptsUsed >= 0 && attemptsUsed < maxAttempts
                    ? Tri.True
                    : Tri.False,
                _ => Tri.Unknown
            };
        });

    public static AccessResult<ICondition<EvaluationSnapshot>> NowAfter(string attribute) =>
        TimeCondition(attribute, ValueComparison.IsAtOrAfter);

    public static AccessResult<ICondition<EvaluationSnapshot>> LessThan(string leftAttribute, string rightAttribute) =>
        !SnapshotAttributes.IsValidName(rightAttribute)
            ? InvalidName()
            : Attribute(leftAttribute, (snapshot, name) => ValueComparison.IsLessThan(
                SnapshotAttributes.Read(snapshot, name), SnapshotAttributes.Read(snapshot, rightAttribute)));

    public static AccessResult<ICondition<EvaluationSnapshot>> LessThanValue(string attribute, object? limit) =>
        !ValueComparison.IsOrderedConstant(limit)
            ? Invalid("LessThan requires an integer or time constant.")
            : Attribute(attribute, (snapshot, name) => ValueComparison.IsLessThan(
                SnapshotAttributes.Read(snapshot, name), limit));

    private static AccessResult<ICondition<EvaluationSnapshot>> TimeCondition(
        string attribute, Func<DateTimeOffset?, DateTimeOffset?, Tri> compare) =>
        Attribute(attribute, (snapshot, name) => SnapshotAttributes.Read(snapshot, name) is DateTimeOffset limit
            ? compare(snapshot.Now, limit)
            : Tri.Unknown);

    private static AccessResult<ICondition<EvaluationSnapshot>> Attribute(
        string attribute, Func<EvaluationSnapshot, string, Tri> evaluate) =>
        SnapshotAttributes.IsValidName(attribute)
            ? Create(snapshot => evaluate(snapshot, attribute))
            : InvalidName();

    private static AccessResult<ICondition<EvaluationSnapshot>> Create(Func<EvaluationSnapshot, Tri> evaluate) =>
        AccessResult<ICondition<EvaluationSnapshot>>.Success(new SnapshotCondition(evaluate));

    private static AccessResult<ICondition<EvaluationSnapshot>> InvalidName() =>
        Invalid("Attribute name must match ^[A-Za-z][A-Za-z0-9_.]{0,63}$.");

    private static AccessResult<ICondition<EvaluationSnapshot>> Invalid(string message) =>
        AccessResult<ICondition<EvaluationSnapshot>>.Failure(AccessErrorCode.InvalidConfiguration, message);

    private sealed class SnapshotCondition(Func<EvaluationSnapshot, Tri> evaluate) : ICondition<EvaluationSnapshot>
    {
        public Tri Evaluate(EvaluationSnapshot context) => context is null ? Tri.Unknown : evaluate(context);
    }
}
