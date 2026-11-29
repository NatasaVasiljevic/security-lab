using Platform.Identity.Enums;

namespace Platform.Identity.Models;

/// <param name="Role">No default: a place that forgets the role would silently get Student, which needs no MFA.</param>
public sealed record FederatedLoginResult(FederatedLoginOutcome Outcome, Guid? AccountId, AccountRole Role)
{
    public bool IsSuccess => Outcome is FederatedLoginOutcome.Linked or FederatedLoginOutcome.NewlyLinked;

    public static FederatedLoginResult Existing(Guid accountId, AccountRole role) =>
        new(FederatedLoginOutcome.Linked, accountId, role);
    public static FederatedLoginResult New(Guid accountId, AccountRole role) =>
        new(FederatedLoginOutcome.NewlyLinked, accountId, role);
    // No account, so no role; the value is never read for a refused login.
    public static FederatedLoginResult Refused(FederatedLoginOutcome outcome) => new(outcome, null, default);
}
