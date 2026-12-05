using Platform.Identity.Enums;

namespace Platform.Identity.Interfaces.Federation;

/// <summary>
/// IDN-08: decides whether a first login may store a new (issuer, subject) link for an account.
/// Asked only when no link exists yet; a stored link is never re-checked here.
/// </summary>
public interface IFederatedLinkApproval
{
    bool AllowsFirstLink(Guid accountId, AccountRole role, string issuer, string subject);
}