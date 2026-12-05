using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NUnit.Framework;
using Platform.Access.Contracts;
using Platform.Access.Domain.Constants;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Access.Tests.Support;

namespace Platform.Access.Tests.Grants;

[TestFixture]
[Property("RequirementId", "ACC-08")]
public sealed class ResultsSensitiveReadProductionHostTests
{
    private const string AuthoringConnection =
        "Host=127.0.0.1;Port=1;Database=acc08_results_authoring;Username=test;Password=test;Timeout=1";
    private const string MembershipConnection =
        "Host=127.0.0.1;Port=1;Database=acc08_results_membership;Username=test;Password=test;Timeout=1";

    private readonly Guid adminId = Guid.NewGuid();
    private RecordingAuditWriter audit = null!;
    private FakeGrantReader grants = null!;

    private SubjectRef Admin => new(adminId.ToString("D"), AccountState.Active, SystemRole.Administrator);

    [SetUp]
    public void SetUp()
    {
        audit = new RecordingAuditWriter();
        grants = new FakeGrantReader((holder, action, _) => ValueTask.FromResult<IReadOnlyList<ElevatedGrant>>(
        [
            new ElevatedGrant(Guid.NewGuid(), holder, Guid.NewGuid(), action,
                new GrantScope(GrantScopeKind.Resource, "attempt-9"), "incident review",
                DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddHours(1), false)
        ]));
    }

    private WebApplicationFactory<Program> ProductionHost() =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Production");
            builder.UseSetting("ConnectionStrings:Authoring", AuthoringConnection);
            builder.UseSetting("ConnectionStrings:Membership", MembershipConnection);
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IElevatedGrantReader>();
                services.AddSingleton<IElevatedGrantReader>(grants);
                services.RemoveAll<IAccessAuditWriter>();
                services.AddSingleton<IAccessAuditWriter>(audit);
            });
        });

    private AccessRequest Request(string action, string correlationId) =>
        new(Admin, action, new ResourceRef("attempt", "attempt-9"), correlationId);

    [Test]
    public async Task ACC08_ResultsSensitiveRead_ProductionHostWithValidGrant_DeniesNoPolicy()
    {
        using var factory = ProductionHost();
        var decision = await factory.Services.GetRequiredService<IAccessDecision>()
            .DecideAsync(Request(AccessActions.ResultsSensitiveRead.Id, "acc08-results-production"));

        Assert.Multiple(() =>
        {
            Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Deny));
            Assert.That(decision.DenialReason, Is.EqualTo(AccessDenialReason.NoPolicy));
            Assert.That(decision.GrantId, Is.Null);
            Assert.That(decision.CourseId, Is.Null);
            Assert.That(decision.CorrelationId, Is.EqualTo("acc08-results-production"));
            Assert.That(grants.Calls, Is.Empty);
            Assert.That(audit.Entries, Has.Count.EqualTo(1));
            Assert.That(audit.Entries.Single().Request.CorrelationId, Is.EqualTo("acc08-results-production"));
            Assert.That(audit.Entries.Single().Decision.DenialReason, Is.EqualTo(AccessDenialReason.NoPolicy));
        });
    }

    [TestCase("results.sensitive.export")]
    [TestCase("evaluation.task.process")]
    public async Task ACC08_UnknownAction_ProductionHost_DeniesUnknownActionNotNoPolicy(string action)
    {
        using var factory = ProductionHost();
        var decision = await factory.Services.GetRequiredService<IAccessDecision>()
            .DecideAsync(Request(action, "acc08-catalog-unknown"));

        var entry = audit.Entries.Single();
        Assert.Multiple(() =>
        {
            Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Deny));
            Assert.That(decision.DenialReason, Is.EqualTo(AccessDenialReason.UnknownAction));
            Assert.That(grants.Calls, Is.Empty);
            Assert.That(entry.Request.Action, Is.EqualTo(action));
            Assert.That(entry.Decision, Is.EqualTo(decision));
        });
    }
}
