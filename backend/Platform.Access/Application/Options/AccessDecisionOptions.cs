using Platform.Access.Domain.Enums;
using Platform.Access.Contracts;

namespace Platform.Access.Application.Options;

public sealed class AccessDecisionOptions
{
    private static readonly TimeSpan MaximumTimerDelay = TimeSpan.FromMilliseconds(uint.MaxValue - 1);

    public TimeSpan PolicyTimeout { get; init; } = TimeSpan.FromSeconds(2);

    public TimeSpan AuditTimeout { get; init; } = TimeSpan.FromSeconds(1);

    public AccessResult Validate()
    {
        if (!IsValidDelay(PolicyTimeout))
        {
            return InvalidTimeout(nameof(PolicyTimeout));
        }

        return IsValidDelay(AuditTimeout) ? AccessResult.Success : InvalidTimeout(nameof(AuditTimeout));
    }

    internal static bool IsValidDelay(TimeSpan delay) =>
        delay > TimeSpan.Zero && delay <= MaximumTimerDelay;

    private static AccessResult InvalidTimeout(string name) =>
        AccessResult.Failure(AccessErrorCode.InvalidTimeout, $"{name} is outside the supported timer range.");
}
