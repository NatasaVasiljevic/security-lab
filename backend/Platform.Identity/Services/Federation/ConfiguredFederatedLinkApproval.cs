using Microsoft.Extensions.Options;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Federation;
using Platform.Identity.Options.Federation;

namespace Platform.Identity.Services.Federation;

/// <summary>
/// IDN-08: a Student account may be linked by its verified e-mail. Every other role (Teacher, Administrator and
/// any role added later) is linked only when the exact (account, issuer, subject) is approved in configuration.
/// Fail closed: a new role is privileged until someone decides otherwise here.
/// </summary>
internal sealed class ConfiguredFederatedLinkApproval(
    IOptions<FederatedLinkApprovalOptions> options) : IFederatedLinkApproval
{
    public bool AllowsFirstLink(Guid accountId, AccountRole role, string issuer, string subject)
    {
        if (role == AccountRole.Student)
            return true;

        return options.Value.ApprovedLinks.Any(link =>
            link.AccountId == accountId &&
            string.Equals(link.Issuer, issuer, StringComparison.Ordinal) &&
            string.Equals(link.Subject, subject, StringComparison.Ordinal));
    }
}