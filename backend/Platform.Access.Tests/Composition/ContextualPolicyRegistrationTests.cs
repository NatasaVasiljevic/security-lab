
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Platform.Access.Application.Options;
using Platform.Access.Application.Rules;
using Platform.Access.Application.Snapshots;
using Platform.Access.Composition;
using Platform.Access.Contracts;
using Platform.Access.Domain.Constants;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Access.Infrastructure.Grants;
using Platform.Access.Infrastructure.Guards;
using Platform.Access.Infrastructure.Membership;
using Platform.Access.Infrastructure.Policies;
using Platform.Access.Infrastructure.Resources;
using Platform.Access.Tests.Support;

namespace Platform.Access.Tests.Composition;

[TestFixture]
[Property("RequirementId", "ACC-08")]
public sealed class ContextualPolicyRegistrationTests
{
    private static readonly Guid AccountId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid CourseId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly ResourceRef Attempt = new("attempt", "attempt-1");

    private sealed class TrueCondition : ICondition<EvaluationSnapshot>
    {
        public Tri Evaluate(EvaluationSnapshot context) => Tri.True;
    }

    [Test]
    public void ACC08_DI_SnapshotLoader_IsRegistered()
    {
        var services = new ServiceCollection();

        services.AddAccessControl();

        using var provider = services.BuildServiceProvider();

        Assert.That(
            provider.GetService<IEvaluationSnapshotLoader>(),
            Is.InstanceOf<EvaluationSnapshotLoader>());
    }

    [Test]
    public void ACC08_DI_GrantReader_HasFailClosedFallback()
    {
        var services = new ServiceCollection();

        services.AddAccessControl();

        using var provider = services.BuildServiceProvider();

        Assert.That(
            provider.GetService<IElevatedGrantReader>(),
            Is.InstanceOf<EmptyElevatedGrantReader>());
    }

    [Test]
    public void ACC08_DI_OwnershipGuard_IsRegistered()
    {
        var services = new ServiceCollection();

        services.AddAccessControl();

        using var provider = services.BuildServiceProvider();

        Assert.That(
            provider.GetService<OwnershipScopeGuard>(),
            Is.Not.Null);
    }

    [Test]
    public void ACC08_AddContextualRules_AfterAddAccessControl_IsRejected()
    {
        var services = new ServiceCollection();

        services.AddAccessControl();

        var rules = RuleSet<EvaluationSnapshot>.Create(
        [
            Rule<EvaluationSnapshot>.Create(
                "rule.test",
                new TrueCondition()).RequireValue()
        ]).RequireValue();

        Assert.That(services.TryAddContextualRules(AccessActions.AttemptRead.Id, rules).Error?.Code,
            Is.EqualTo(AccessErrorCode.RegistrationClosed));
    }

    [Test]
    public void ACC08_RequiredG8Actions_AreDeclaredInTheCatalogAndRuleSets()
    {
        var catalogIds = AccessActions.All.Select(action => action.Id).ToHashSet(StringComparer.Ordinal);
        var ruleActions = ContextualAccessRules.Create().RequireValue().Keys.ToHashSet(StringComparer.Ordinal);

        Assert.That(ContextualAccessRules.RequiredActions, Is.EquivalentTo(ruleActions));
        Assert.That(ContextualAccessRules.RequiredActions.IsSubsetOf(catalogIds), Is.True);
    }

    [Test]
    public async Task ACC08_MissingRequiredG8Rules_DenyDespiteG6AndG7Permit()
    {
        using var provider = BuildProvider(omitRequiredAction: AccessActions.AttemptSubmit.Id);
        var decision = await provider.GetRequiredService<IAccessDecision>().DecideAsync(
            Request(AccessActions.AttemptSubmit.Id));

        Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Deny));
        Assert.That(decision.DenialReason, Is.EqualTo(AccessDenialReason.PolicyError));
    }

    [Test]
    public async Task ACC08_ValidG8Rules_PermitWhenAllLevelsPermit()
    {
        using var provider = BuildProvider();
        var decision = await provider.GetRequiredService<IAccessDecision>().DecideAsync(
            Request(AccessActions.AttemptSubmit.Id));

        Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Allow));
    }

    [Test]
    public async Task ACC08_ThrowingG8Condition_CentralDecisionDeniesWithPolicyError()
    {
        var condition = new ThrowingCondition<EvaluationSnapshot>();
        using var provider = BuildProvider(submitCondition: condition);
        var decision = await provider.GetRequiredService<IAccessDecision>().DecideAsync(
            Request(AccessActions.AttemptSubmit.Id));

        Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Deny));
        Assert.That(decision.DenialReason, Is.EqualTo(AccessDenialReason.PolicyError));
        Assert.That(condition.Calls, Is.EqualTo(1));
    }

    [Test]
    public async Task ACC08_ComposedPolicy_DeniesWhenSnapshotSourceFails()
    {
        using var provider = BuildProvider(snapshotSourceFails: true);
        var decision = await provider.GetRequiredService<IAccessDecision>().DecideAsync(
            Request(AccessActions.AttemptSubmit.Id));

        Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Deny));
        Assert.That(decision.DenialReason, Is.EqualTo(AccessDenialReason.PolicyError));
    }

    [Test]
    public async Task ACC08_G7OnlyAction_RemainsAvailableWithoutAG8RuleSet()
    {
        using var provider = BuildProvider();
        var decision = await provider.GetRequiredService<IAccessDecision>().DecideAsync(
            Request(AccessActions.AttemptRead.Id));

        Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Allow));
    }

    [Test]
    public async Task ACC08_ComposedPolicy_RequiresCanonicalSubjectId()
    {
        using var provider = BuildProvider();
        var decisions = provider.GetRequiredService<IAccessDecision>();
        var request = Request(AccessActions.AttemptRead.Id);
        var allowed = await decisions.DecideAsync(request);
        var nonCanonical = request with { Subject = request.Subject! with { Id = AccountId.ToString("N") } };
        var denied = await decisions.DecideAsync(nonCanonical);

        Assert.That(allowed.Outcome, Is.EqualTo(AccessOutcome.Allow));
        Assert.That(denied.Outcome, Is.EqualTo(AccessOutcome.Deny));
        Assert.That(denied.DenialReason, Is.EqualTo(AccessDenialReason.MissingAttribute));
    }

    [Test]
    public void ACC08_EmptyG8RuleSet_IsRejected()
    {
        Assert.That(RuleSet<EvaluationSnapshot>.Create(Array.Empty<Rule<EvaluationSnapshot>>()).Error?.Code, Is.EqualTo(AccessErrorCode.InvalidConfiguration));
    }

    [Test]
    public void ACC08_DuplicateDefaultRuleRegistration_DoesNotPublishOtherRules()
    {
        var services = new ServiceCollection();
        var rules = ContextualAccessRules.Create().RequireValue();
        var action = AccessActions.AttemptSubmit.Id;
        Assert.That(services.TryAddContextualRules(action, rules[action]).Error, Is.Null);
        var initialCount = services.Count;

        var result = services.TryAddDefaultContextualRules();

        Assert.That(result.Error?.Code, Is.EqualTo(AccessErrorCode.DuplicatePolicy));
        Assert.That(services.Count, Is.EqualTo(initialCount));
    }

    [Test]
    public void ACC08_StartupRejectsMissingRequiredG8Rules()
    {
        using var completeProvider = BuildProvider();
        Assert.That(completeProvider.ValidateAccessConfiguration().Error, Is.Null);

        using var provider = BuildProvider(omitRequiredAction: AccessActions.AttemptSubmit.Id);
        var error = provider.ValidateAccessConfiguration().Error;
        Assert.That(error?.Code, Is.EqualTo(AccessErrorCode.InvalidConfiguration));
        Assert.That(error?.Message, Does.Contain(AccessActions.AttemptSubmit.Id));
        var startupCheck = (IHostedLifecycleService)provider.GetServices<IHostedService>().Single();

        Assert.ThrowsAsync<Platform.Access.Application.Services.AccessConfigurationException>(
            () => startupCheck.StartingAsync(CancellationToken.None));
    }

    private static ServiceProvider BuildProvider(
        string? omitRequiredAction = null,
        bool snapshotSourceFails = false,
        ICondition<EvaluationSnapshot>? submitCondition = null)
    {
        var memberships = new InMemoryMembershipReader();
        memberships.Set(new CourseMembership(
            AccountId,
            CourseId,
            CourseRole.Student,
            MembershipStatus.Active,
            new HashSet<string>(StringComparer.Ordinal)));

        var resources = new InMemoryResourceDescriptorResolver();
        resources.SetCourse(Attempt, CourseId);
        resources.SetOwner(Attempt, AccountId);

        var attributes = InMemoryResourceAttributeResolver.Create("attempt").RequireValue();
        Assert.That(attributes.Set(new ResourceDescriptor(
            Attempt.Type,
            Attempt.Id,
            CourseId,
            AccountId,
            "InProgress",
            new Dictionary<string, AttributeValue>(StringComparer.Ordinal))).Error, Is.Null);

        var services = new ServiceCollection();
        services.AddSingleton(new AccessConfigurationOptions
        {
            RequirePolicyCoverage = true,
            ActionsWithoutPolicy = AccessActions.All.Select(action => action.Id)
                .Except(CourseRolePolicies.All.Select(policy => policy.Action.Id), StringComparer.Ordinal)
                .ToHashSet(StringComparer.Ordinal)
        });
        services.AddSingleton<IMembershipReader>(memberships);
        services.AddSingleton<IResourceDescriptorResolver>(resources);
        services.AddSingleton<IResourceAttributeResolver>(snapshotSourceFails ? new FailedResourceSource() : attributes);
        foreach (var (action, rules) in ContextualAccessRules.Create().RequireValue())
        {
            if (!string.Equals(action, omitRequiredAction, StringComparison.Ordinal))
            {
                var selectedRules = rules;
                if (submitCondition is not null && action == AccessActions.AttemptSubmit.Id)
                {
                    var rule = Rule<EvaluationSnapshot>.Create("rule.attempt.submit.throwing-condition", submitCondition)
                        .RequireValue();
                    selectedRules = RuleSet<EvaluationSnapshot>.Create([rule]).RequireValue();
                }

                Assert.That(services.TryAddContextualRules(action, selectedRules).Error, Is.Null);
            }
        }

        services.AddAccessControl();
        return services.BuildServiceProvider();
    }

    private sealed class FailedResourceSource : IResourceAttributeResolver
    {
        public string ResourceType => Attempt.Type;

        public ValueTask<ResourceDescriptor?> ResolveAsync(ResourceRef resource, CancellationToken cancellationToken) =>
            ValueTask.FromException<ResourceDescriptor?>(new IOException("Resource source unavailable."));
    }

    private static AccessRequest Request(string action) =>
        new(
            new SubjectRef(AccountId.ToString("D"), AccountState.Active),
            action,
            Attempt,
            "g8-test");
}
