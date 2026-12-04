using Microsoft.Extensions.Options;
using Platform.Identity.Entities;

namespace Platform.Identity.Options.Federation;

/// <summary>
/// IDN-08: external identities approved in advance for the first link of a non-Student account.
/// A verified e-mail is enough only for a Student account; every other role needs an entry here.
/// Later logins always use the stored (issuer, subject) link and never read this list.
/// </summary>
public sealed class FederatedLinkApprovalOptions
{
    public const string Section = "Identity:Federation";

    public List<ApprovedExternalLink> ApprovedLinks { get; set; } = [];
}

/// <summary>One approved (account, issuer, subject). Issuer and subject are compared exactly (ordinal).</summary>
public sealed class ApprovedExternalLink
{
    public Guid AccountId { get; set; }

    public string Issuer { get; set; } = string.Empty;

    public string Subject { get; set; } = string.Empty;
}

/// <summary>An invalid or ambiguous approved link stops the start, like the other Identity options.</summary>
public sealed class FederatedLinkApprovalOptionsValidator : IValidateOptions<FederatedLinkApprovalOptions>
{
    public ValidateOptionsResult Validate(string? name, FederatedLinkApprovalOptions options)
    {
        var errors = new List<string>();
        var links = options.ApprovedLinks ?? [];

        for (var i = 0; i < links.Count; i++)
        {
            var link = links[i];
            var prefix = $"{FederatedLinkApprovalOptions.Section}:ApprovedLinks:{i}";

            if (link is null)
            {
                errors.Add($"{prefix} nije podešen.");
                continue;
            }

            if (link.AccountId == Guid.Empty)
                errors.Add($"{prefix}:AccountId mora biti ID postojećeg naloga.");

            if (!ExternalLogin.IsValidIssuer(link.Issuer))
                errors.Add($"{prefix}:Issuer je prazan ili duži od {ExternalLogin.MaxIssuerLength} znakova.");

            if (!ExternalLogin.IsValidSubject(link.Subject))
                errors.Add($"{prefix}:Subject je prazan ili duži od {ExternalLogin.MaxSubjectLength} znakova.");
        }

        var present = links.Where(link => link is not null).ToList();

        // Same rules as the unique indexes on identity.external_logins.
        if (present.GroupBy(link => (link.Issuer, link.Subject)).Any(group => group.Count() > 1))
            errors.Add($"{FederatedLinkApprovalOptions.Section}:ApprovedLinks odobrava isti (Issuer, Subject) više puta.");

        if (present.GroupBy(link => (link.AccountId, link.Issuer)).Any(group => group.Count() > 1))
            errors.Add($"{FederatedLinkApprovalOptions.Section}:ApprovedLinks odobrava istom nalogu više identiteta istog izdavaoca.");

        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}