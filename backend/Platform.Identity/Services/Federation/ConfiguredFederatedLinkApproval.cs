using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Federation;
using Platform.Identity.Options.Federation;

namespace Platform.Identity.Services.Federation;

/// <summary>
/// IDN-08: a Student account may be linked by its verified e-mail. Every other role (Teacher, Administrator and
/// any role added later) is linked only when the exact (account, issuer, subject) is approved in configuration.
/// An account listed in Identity:AdminAccountIds is privileged whatever its role, because IDN-01 and Membership
/// grant administrator rights from that list and not from the role.
/// Fail closed: a new role is privileged until someone decides otherwise here.
/// </summary>
internal sealed class ConfiguredFederatedLinkApproval(
    IOptions<FederatedLinkApprovalOptions> options,
    IConfiguration configuration) : IFederatedLinkApproval
{
    private const string AdminAccountIdsKey = "Identity:AdminAccountIds";

    public bool AllowsFirstLink(Guid accountId, AccountRole role, string issuer, string subject)
    {
        if (role == AccountRole.Student && !IsConfiguredAdministrator(accountId))
            return true;

        return options.Value.ApprovedLinks.Any(link =>
            link.AccountId == accountId &&
            string.Equals(link.Issuer, issuer, StringComparison.Ordinal) &&
            string.Equals(link.Subject, subject, StringComparison.Ordinal));
    }

    // Same key as CreateAccountPolicy and EnrollCourseMemberPolicy. A value that is not a Guid matches no account.
    private bool IsConfiguredAdministrator(Guid accountId)
    {
        var admins = configuration.GetSection(AdminAccountIdsKey).Get<string[]>() ?? [];
        return admins.Any(value => Guid.TryParse(value, out var adminId) && adminId == accountId);
    }
}