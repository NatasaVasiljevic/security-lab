using Platform.Access.Contracts;
using Platform.Access.Domain.Enums;

namespace Platform.Access.Application.Rules;

public sealed record RuleLimits(int MaxRules = RuleLimits.DefaultMaxRules, int MaxDepth = 8, int MaxNodes = 64)
{
    public const int DefaultMaxRules = 24;

    public const int HardMaxRules = 32;

    public static RuleLimits Default { get; } = new();

    public AccessResult Validate() =>
        MaxRules is < 1 or > HardMaxRules || MaxDepth < 1 || MaxNodes < 1
            ? AccessResult.Failure(AccessErrorCode.InvalidConfiguration,
                $"Rule limits must be positive and MaxRules at most {HardMaxRules}.")
            : AccessResult.Success;
}
