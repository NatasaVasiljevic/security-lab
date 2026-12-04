using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using Platform.Access.Contracts;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Api.Modules.Access;
using Platform.Api.Modules.Administration;
using Platform.Api.Modules.Kt1;
using Platform.Api.Security.AccessAudit;

namespace Platform.Coursework.Tests;

public sealed class CourseworkPolicyAuditVersionTests
{
    [TestCase("administration")]
    [TestCase("kt1")]
    [TestCase("attempt")]
    public void CentralDenialAuditKeepsTheOwnerPolicyIdAndVersion(string policyName)
    {
        var store = new DemoStore(NullLogger<DemoStore>.Instance);
        var administration = new AdministrationPolicy(store, store);
        var attempts = new AttemptPolicy(store, store, store);
        IAccessPolicy policy = policyName switch
        {
            "administration" => administration,
            "kt1" => new Kt1ResourcePolicy(attempts, administration),
            _ => attempts,
        };
        const string correlation = "coursework-version-audit";
        var request = new AccessRequest(new(DemoStore.Marko.ToString("D"), AccountState.Active),
            AdministrationPolicy.Read, new("course", DemoStore.Course.ToString("D")), correlation);
        var decision = AccessDecision.Deny(AccessDenialReason.PolicyDenied, correlation, policy.Version, policy.Id);
        var draft = new AccessDeniedAuditMapper().CreateDraft(request, decision);
        Assert.That(draft.Error, Is.Null);
        Assert.That(draft.Value!.Details!["policyId"], Is.EqualTo(policy.Id));
        Assert.That(draft.Value.Details["policyVersion"], Is.EqualTo(policy.Version));
    }
}
