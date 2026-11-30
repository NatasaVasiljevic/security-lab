using Platform.Identity.Models.Sessions;

namespace Platform.Identity.Interfaces.Accounts;

public interface IAccountAdministrationDecision
{
    bool CanChangeAccountStatus(CallerIdentity caller);

    /// <summary>IDN-05: second-line check for an administrator unlock (Access already checked <c>account.unlock</c>).</summary>
    bool CanUnlockAccount(CallerIdentity caller);
}