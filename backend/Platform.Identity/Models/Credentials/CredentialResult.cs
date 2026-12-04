using Platform.Identity.Enums;

namespace Platform.Identity.Models.Credentials;

/// <param name="IsValid">True only when the account exists, is not locked and the password matches.</param>
/// <param name="Role">No default: a place that forgets the role would silently get Student, which needs no MFA.</param>
/// <param name="IsLockedOut">IDN-05: for the audit only. The client must get the same answer as for a wrong password.</param>
public sealed record CredentialResult(
    bool IsValid,
    AccountRole Role,
    Guid AccountId = default,
    AccountStatus Status = default,
    bool IsLockedOut = false)
{
    // No valid account, so no role; the value is never read.
    public static CredentialResult Invalid { get; } = new(false, default);

    public static CredentialResult LockedOut(Guid accountId) => new(false, default, accountId, IsLockedOut: true);
}
