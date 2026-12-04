using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.AspNetCore.Builder;
using Platform.Access.Middleware;
using Platform.Access.Application.Options;
using Platform.Access.Application.Services;
using Platform.Access.Composition;
using Platform.Access.Contracts;
using Platform.Access.Domain.Constants;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Access.Infrastructure.Catalog;
using Platform.Access.Infrastructure.Membership;
using Platform.Access.Infrastructure.Policies;
using Platform.Access.Infrastructure.Resources;
using Platform.Access.Tests.Support;

namespace Platform.Access.Tests;

[TestFixture]
[Property("RequirementId", "ACC-05")]
public class ConfigurationValidationTests
{
    private sealed class RegisteredPolicy : IAccessPolicy
    {
        public RegisteredPolicy()
        {
        }

        public string Id => "test.registered";
        public string Version => "1";

        public ValueTask<bool> EvaluateAsync(
            AccessRequest request,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(true);
    }

    private sealed class ScopedDependency
    {
    }

    private sealed class ScopedDependencyPolicy : IAccessPolicy
    {
        private readonly ScopedDependency dependency;

        public ScopedDependencyPolicy(ScopedDependency dependency)
        {
            this.dependency = dependency;
        }

        public string Id => "test.scoped-dependency";
        public string Version => "1";

        public ValueTask<bool> EvaluateAsync(
            AccessRequest request,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(dependency is not null);
    }

    [Test]
    public void ACC05_Catalog_ContainsExactlyAccessActions_AllValidAndUnique()
    {
        var catalog = new InMemoryActionCatalog();
        var ids = AccessActions.All.Select(a => a.Id).ToArray();

        Assert.That(ids.Distinct(StringComparer.Ordinal).Count(), Is.EqualTo(ids.Length));
        Assert.That(catalog.Definitions.Count, Is.EqualTo(ids.Length));
        Assert.That(AccessActions.RequiredIds.All(id => catalog.Contains(id)), Is.True);
        Assert.That(ids.All(id => catalog.Contains(id)), Is.True);
        Assert.That(catalog.TryGet("audit.events.read", out var auditAction), Is.True);
        Assert.That(auditAction, Is.EqualTo(new ActionDefinition(
            "audit.events.read",
            ActionScope.Course,
            "course",
            false)));
    }

    [TestCase("course.read", false)]
    [TestCase("course.create", true)]
    [TestCase("course.archive", true)]
    [TestCase("group.read", false)]
    [TestCase("group.create", true)]
    [TestCase("group.member.add", true)]
    [TestCase("group.member.remove", true)]
    [TestCase("material.read", false)]
    public void ACC05_ApprovedAuthenticatedActions_HaveExpectedScopeAndPrivilege(
        string action,
        bool privileged)
    {
        var catalog = new InMemoryActionCatalog();

        Assert.That(catalog.TryGet(action, out var definition), Is.True);
        Assert.That(definition, Is.EqualTo(new ActionDefinition(
            action,
            ActionScope.Authenticated,
            null,
            privileged)));
    }

    [Test]
    public void ACC05_UnknownAction_RemainsAbsentFromCatalog()
    {
        var catalog = new InMemoryActionCatalog();

        Assert.That(catalog.Contains("course.read.unknown"), Is.False);
        Assert.That(catalog.TryGet("course.read.unknown", out _), Is.False);
    }

    [Test]
    public async Task ACC05_Composition_RegistersAdditionalActionAndPolicyBeforeBuild()
    {
        var services = new ServiceCollection();
        services.AddAccessAction<RegisteredPolicy>(
            new ActionDefinition("example.read", ActionScope.Authenticated, null, false));
        services.AddAccessControl();

        await using var provider = services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        var catalog = provider.GetRequiredService<IActionCatalog>();
        var decision = provider.GetRequiredService<IAccessDecision>();

        Assert.That(catalog.Contains("example.read"), Is.True);
        var result = await decision.DecideAsync(
            new AccessRequest(
                new SubjectRef("user-1", AccountState.Active),
                "example.read",
                null,
                "registration-test"));
        Assert.That(result.Outcome, Is.EqualTo(AccessOutcome.Allow));
    }

    [Test]
    public void ACC05_Composition_RejectsDuplicateActionAndPolicyRegistrations()
    {
        var services = new ServiceCollection();

        Assert.That(services.TryAddAccessAction<RegisteredPolicy>(AccessActions.LabRead).Error?.Code,
            Is.EqualTo(AccessErrorCode.DuplicateAction));
        Assert.That(services.TryAddAccessPolicy<RegisteredPolicy>("unknown.action").Error?.Code,
            Is.EqualTo(AccessErrorCode.UnknownAction));
        Assert.That(services.TryAddAccessPolicy<RegisteredPolicy>("audit.events.read").Error, Is.Null);
        var count = services.Count;
        Assert.That(services.TryAddAccessPolicy<RegisteredPolicy>("audit.events.read").Error?.Code,
            Is.EqualTo(AccessErrorCode.DuplicatePolicy));
        Assert.That(services.Count, Is.EqualTo(count));
    }

    [Test]
    public void ACC05_Composition_AcceptsSingletonPolicyRegistration()
    {
        var services = new ServiceCollection();
        services.AddSingleton<RegisteredPolicy>();

        Assert.DoesNotThrow(
            () => services.AddAccessPolicy<RegisteredPolicy>("audit.events.read"));
        Assert.That(
            services.Count(descriptor => descriptor.ServiceType == typeof(RegisteredPolicy)),
            Is.EqualTo(1));
    }

    [Test]
    public void ACC05_Composition_ScopeValidationRejectsScopedPolicyDependency()
    {
        var services = new ServiceCollection();
        services.AddScoped<ScopedDependency>();
        services.AddSingleton<ScopedDependencyPolicy>();
        services.AddAccessPolicy<ScopedDependencyPolicy>("audit.events.read");
        services.AddAccessControl();

        var exception = Assert.Throws<AggregateException>(
            () => services.BuildServiceProvider(
                new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true }));

        Assert.That(
            exception!.Flatten().InnerExceptions,
            Has.Some.InstanceOf<InvalidOperationException>());
    }

    [Test]
    public async Task ACC05_Composition_CoursePolicyUsesSingletonSafeReaders()
    {
        var accountId = Guid.NewGuid();
        var courseId = Guid.NewGuid();
        var resource = new ResourceRef("laboratory", "lab-1");
        var memberships = new InMemoryMembershipReader();
        memberships.Set(new CourseMembership(
            accountId,
            courseId,
            CourseRole.Teacher,
            MembershipStatus.Active,
            new HashSet<string>(StringComparer.Ordinal)));
        var resources = new InMemoryResourceDescriptorResolver();
        Assert.That(resources.SetCourse(resource, courseId).Error, Is.Null);

        var services = new ServiceCollection();
        services.AddSingleton<IMembershipReader>(memberships);
        services.AddSingleton<IResourceDescriptorResolver>(resources);
        services.AddSingleton<TimeProvider>(TimeProvider.System);
        services.AddSingleton<IResourceAttributeResolver>(new TestResourceAttributeResolver("laboratory", resources));
        services.AddAccessControl();

        await using var provider = services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        var result = await provider.GetRequiredService<IAccessDecision>().DecideAsync(
            new AccessRequest(
                new SubjectRef(accountId.ToString("D"), AccountState.Active),
                "lab.draft.manage",
                resource,
                "scoped-course-policy"));

        Assert.That(result.Outcome, Is.EqualTo(AccessOutcome.Allow));
    }

    [Test]
    public void ACC05_Catalog_RejectsDuplicateRegistration()
    {
        var catalog = new InMemoryActionCatalog();

        Assert.That(catalog.Register(AccessActions.LabRead).Error?.Code,
            Is.EqualTo(AccessErrorCode.DuplicateAction));
    }

    [TestCase("Lab.Create")]
    [TestCase("lab.create ")]
    [TestCase("lab.create\n")]
    [TestCase("lab")]
    [TestCase("")]
    public void ACC05_Catalog_RejectsInvalidActionId(string action)
    {
        var catalog = new InMemoryActionCatalog();

        Assert.That(catalog.Register(new ActionDefinition(action, ActionScope.System, null, false)).Error?.Code,
            Is.EqualTo(AccessErrorCode.InvalidDefinition));
        Assert.That(catalog.Contains(action), Is.False);
    }

    [Test]
    public void ACC05_Catalog_RejectsCourseActionWithoutResourceType()
    {
        var catalog = new InMemoryActionCatalog();

        Assert.That(catalog.Register(new ActionDefinition("lab.export", ActionScope.Course, null, false)).Error?.Code,
            Is.EqualTo(AccessErrorCode.InvalidDefinition));
    }

    [Test]
    public void ACC05_Catalog_RejectsUnknownScope()
    {
        var catalog = new InMemoryActionCatalog();

        Assert.That(catalog.Register(new ActionDefinition("lab.unknown.scope", ActionScope.Unknown, null, false)).Error?.Code,
            Is.EqualTo(AccessErrorCode.InvalidDefinition));
    }

    [Test]
    public async Task ACC05_Catalog_RejectsInvalidResourceTypeUsingMetadataRules()
    {
        var catalog = new InMemoryActionCatalog();

        Assert.That(catalog.Register(new ActionDefinition(
                "lab.invalid.resource",
                ActionScope.Course,
                new string('a', 65),
                false)).Error?.Code,
            Is.EqualTo(AccessErrorCode.InvalidDefinition));

        await using var app = WebApplication.CreateBuilder().Build();
        app.MapGet("/a", () => "x").RequireAccess("lab.read", new string('a', 65), "id");
        Assert.That(app.ValidateAccessEndpoints().Error?.Code, Is.EqualTo(AccessErrorCode.InvalidEndpoint));
    }


    [Test]
    public void ACC05_Registry_RejectsDuplicatePolicy()
    {
        var registry = new InMemoryAccessPolicyRegistry();
        registry.Register("lab.read", FakePolicy.Permit());

        Assert.That(registry.Register("lab.read", FakePolicy.Refuse()).Error?.Code,
            Is.EqualTo(AccessErrorCode.DuplicatePolicy));
    }

    [TestCase("Lab.Read")]
    [TestCase("lab.read\n")]
    [TestCase("lab")]
    public void ACC05_Registry_RejectsInvalidActionId(string action)
    {
        var registry = new InMemoryAccessPolicyRegistry();

        Assert.That(registry.Register(action, FakePolicy.Permit()).Error?.Code,
            Is.EqualTo(AccessErrorCode.InvalidPolicy));
    }

    [Test]
    public void ACC05_Registry_RejectsNullAndBlankIdentityPolicies()
    {
        var registry = new InMemoryAccessPolicyRegistry();

        Assert.That(registry.Register("lab.read", null!).Error?.Code,
            Is.EqualTo(AccessErrorCode.InvalidPolicy));
        Assert.That(registry.Register("lab.read", new FakePolicy((_, _) => ValueTask.FromResult(true), id: " ")).Error?.Code,
            Is.EqualTo(AccessErrorCode.InvalidPolicy));
        Assert.That(registry.Register("lab.read", new FakePolicy((_, _) => ValueTask.FromResult(true), version: "")).Error?.Code,
            Is.EqualTo(AccessErrorCode.InvalidPolicy));
    }



    [Test]
    public void ACC05_Validator_PolicyForUnregisteredAction_Rejected()
    {
        var catalog = new InMemoryActionCatalog();

        Assert.That(AccessConfigurationValidator.Validate(catalog, ["attempt.export"], new AccessConfigurationOptions()).Error?.Code,
            Is.EqualTo(AccessErrorCode.InvalidConfiguration));
    }

    [Test]
    public void ACC05_Validator_InvalidActionIdInRegistry_Rejected()
    {
        var catalog = new InMemoryActionCatalog();

        Assert.That(AccessConfigurationValidator.Validate(catalog, ["Lab.Read"], new AccessConfigurationOptions()).Error?.Code,
            Is.EqualTo(AccessErrorCode.InvalidConfiguration));
    }

    [Test]
    public void ACC05_Validator_ExemptionForUnknownAction_Rejected()
    {
        var catalog = new InMemoryActionCatalog();
        var options = new AccessConfigurationOptions { ActionsWithoutPolicy = new HashSet<string> { "nope.nothing" } };

        Assert.That(AccessConfigurationValidator.Validate(catalog, [], options).Error?.Code,
            Is.EqualTo(AccessErrorCode.InvalidConfiguration));
    }

    [Test]
    public void ACC05_Validator_ExemptActionThatAlsoHasPolicy_Rejected()
    {
        var catalog = new InMemoryActionCatalog();
        var options = new AccessConfigurationOptions { ActionsWithoutPolicy = new HashSet<string> { "lab.read" } };

        Assert.That(AccessConfigurationValidator.Validate(catalog, ["lab.read"], options).Error?.Code,
            Is.EqualTo(AccessErrorCode.InvalidConfiguration));
    }

    [Test]
    public void ACC05_Validator_LenientMode_ReportsUncoveredActionsWithoutThrowing()
    {
        var catalog = new InMemoryActionCatalog();

        var uncovered = AccessConfigurationValidator.Validate(catalog, ["lab.read"], new AccessConfigurationOptions());

        Assert.That(uncovered.Error, Is.Null);
        Assert.That(uncovered.Value!.Contains("lab.read"), Is.False);
        Assert.That(uncovered.Value!.Count, Is.EqualTo(AccessActions.All.Count - 1));
    }

    [Test]
    public void ACC05_Validator_StrictMode_RejectsActionWithoutPolicyOrExemption()
    {
        var catalog = new InMemoryActionCatalog();
        var options = new AccessConfigurationOptions { RequirePolicyCoverage = true };

        Assert.That(AccessConfigurationValidator.Validate(catalog, ["lab.read"], options).Error?.Code,
            Is.EqualTo(AccessErrorCode.InvalidConfiguration));
    }

    [Test]
    public void ACC05_Validator_StrictMode_AcceptsFullCoverageViaPoliciesAndExemptions()
    {
        var catalog = new InMemoryActionCatalog();
        var all = AccessActions.All.Select(a => a.Id).ToArray();
        var options = new AccessConfigurationOptions
        {
            RequirePolicyCoverage = true,
            ActionsWithoutPolicy = all.Skip(1).ToHashSet(StringComparer.Ordinal)
        };

        var uncovered = AccessConfigurationValidator.Validate(catalog, [all[0]], options);

        Assert.That(uncovered.Value!.Count, Is.EqualTo(0));
    }


    [Test]
    public async Task ACC05_Startup_WithExplicitPolicyExemptions_Succeeds()
    {
        await using var provider = BuildProvider(ConfigureCoursePolicyCoverage);
        Assert.That(provider.ValidateAccessConfiguration().Error, Is.Null);
    }

    [Test]
    public async Task ACC05_Startup_FreezesActionAndPolicyRegistration()
    {
        await using var provider = BuildProvider(ConfigureCoursePolicyCoverage);
        Assert.That(provider.ValidateAccessConfiguration().Error, Is.Null);

        var catalog = provider.GetRequiredService<InMemoryActionCatalog>();
        var registry = provider.GetRequiredService<InMemoryAccessPolicyRegistry>();

        Assert.That(catalog.Register(new ActionDefinition("module.extra", ActionScope.Authenticated, null, false)).Error?.Code,
            Is.EqualTo(AccessErrorCode.RegistrationClosed));
        Assert.That(registry.Register("module.extra", FakePolicy.Permit()).Error?.Code,
            Is.EqualTo(AccessErrorCode.RegistrationClosed));
    }

    [Test]
    public async Task ACC05_Startup_PolicyForUnknownAction_PreventsStart()
    {
        await using var provider = BuildProvider(services =>
            services.AddAccessPolicy<RegisteredPolicy>("attempt.export"));

        Assert.That(provider.ValidateAccessConfiguration().Error?.Code, Is.EqualTo(AccessErrorCode.UnknownAction));
    }

    [Test]
    public async Task ACC05_Startup_LateRegistrationIsRejectedWithoutAddingPolicy()
    {
        await using var provider = BuildProvider(services =>
        {
            ConfigureCoursePolicyCoverage(services);
            services.AddAccessControl();
            services.AddAccessPolicy<RegisteredPolicy>("audit.events.read");
        });

        Assert.That(provider.ValidateAccessConfiguration().Error?.Code, Is.EqualTo(AccessErrorCode.RegistrationClosed));
        Assert.That(provider.GetRequiredService<IAccessPolicyRegistry>().TryGet("audit.events.read", out _), Is.False);
    }

    [Test]
    public void ACC05_Startup_StrictCoverageWithMissingPolicies_PreventsStart()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton(new AccessConfigurationOptions { RequirePolicyCoverage = true });
        var startupProbe = new StartupProbe();
        builder.Services.AddSingleton<IHostedService>(startupProbe);
        builder.Services.AddAccessControl();

        using var host = builder.Build();
        Assert.That(host.Services.ValidateAccessConfiguration().Error?.Code, Is.EqualTo(AccessErrorCode.InvalidConfiguration));
        // The Generic Host lifecycle requires a faulted task when a host calls StartAsync directly.
        Assert.ThrowsAsync<AccessConfigurationException>(() => host.StartAsync());
        Assert.That(startupProbe.Started, Is.False);
    }

    private sealed class StartupProbe : IHostedService
    {
        public bool Started { get; private set; }

        public Task StartAsync(CancellationToken cancellationToken)
        {
            Started = true;
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    [Test]
    public async Task ACC05_Composition_ResolvedEngine_DeniesUnknownAction()
    {
        await using var provider = BuildProvider(_ => { });
        var decision = await provider.GetRequiredService<IAccessDecision>().DecideAsync(
            new AccessRequest(new SubjectRef("demo", AccountState.Active), "demo.unknown", null, "c1"));

        Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Deny));
        Assert.That(decision.DenialReason, Is.EqualTo(AccessDenialReason.UnknownAction));
    }

    [Test]
    public async Task ACC05_Composition_NewKnownActionWithoutPolicy_DeniedByDefault()
    {
        var engine = new EngineFixture();
        engine.Catalog.Register("attempt.export");
        var decision = await engine.Engine().DecideAsync(
            new AccessRequest(new SubjectRef("demo", AccountState.Active), "attempt.export", null, "c2"));

        Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Deny));
        Assert.That(decision.DenialReason, Is.EqualTo(AccessDenialReason.NoPolicy));
    }

    [Test]
    public async Task ACC05_Composition_CourseActionWithoutMembershipData_NeverAllowed()
    {

        await using var provider = BuildProvider(_ => { });

        var decision = await provider.GetRequiredService<IAccessDecision>().DecideAsync(
            new AccessRequest(new SubjectRef("demo", AccountState.Active), "lab.read", new ResourceRef("laboratory", "1"), "c3"));

        Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Deny));
    }

    [Test]
    public async Task ACC05_Composition_AuditActionWithoutPolicyOrCorrectResource_IsDenied()
    {
        await using var provider = BuildProvider(_ => { });
        var decision = provider.GetRequiredService<IAccessDecision>();

        var missingPolicy = await decision.DecideAsync(
            new AccessRequest(
                new SubjectRef("demo", AccountState.Active),
                "audit.events.read",
                new ResourceRef("course", "course-1"),
                "audit-no-policy"));
        var wrongResource = await decision.DecideAsync(
            new AccessRequest(
                new SubjectRef("demo", AccountState.Active),
                "audit.events.read",
                new ResourceRef("attempt", "attempt-1"),
                "audit-wrong-resource"));

        Assert.That(missingPolicy.Outcome, Is.EqualTo(AccessOutcome.Deny));
        Assert.That(missingPolicy.DenialReason, Is.EqualTo(AccessDenialReason.NoPolicy));
        Assert.That(wrongResource.Outcome, Is.EqualTo(AccessOutcome.Deny));
        Assert.That(wrongResource.DenialReason, Is.EqualTo(AccessDenialReason.PolicyError));
    }

    [Test]
    public void ACC05_Composition_AddAccessControl_IsIdempotent()
    {
        var services = new ServiceCollection();
        services.AddAccessControl();
        services.AddAccessControl();

        Assert.That(services.Count(descriptor => descriptor.ServiceType == typeof(IHostedService)), Is.EqualTo(1));
    }

    private static ServiceProvider BuildProvider(Action<IServiceCollection> configure)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        configure(services);
        services.AddAccessControl();
        return services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
    }

    private static void ConfigureCoursePolicyCoverage(IServiceCollection services)
    {
        services.AddDefaultContextualRules();

        var actionsWithPolicies = CourseRolePolicies.All
            .Select(definition => definition.Action.Id)
            .ToHashSet(StringComparer.Ordinal);
        var actionsWithoutPolicies = AccessActions.All
            .Select(definition => definition.Id)
            .Where(action => !actionsWithPolicies.Contains(action))
            .ToHashSet(StringComparer.Ordinal);

        services.AddSingleton(new AccessConfigurationOptions
        {
            RequirePolicyCoverage = true,
            ActionsWithoutPolicy = actionsWithoutPolicies
        });
    }

    private sealed class TestResourceAttributeResolver
    : IResourceAttributeResolver
    {
        private readonly InMemoryResourceDescriptorResolver resources;

        public string ResourceType { get; }

        public TestResourceAttributeResolver(
            string resourceType,
            InMemoryResourceDescriptorResolver resources)
        {
            ResourceType = resourceType;
            this.resources = resources;
        }

        public async ValueTask<ResourceDescriptor?> ResolveAsync(
            ResourceRef resource,
            CancellationToken cancellationToken)
        {
            if (cancellationToken.IsCancellationRequested)
                return await ValueTask.FromCanceled<ResourceDescriptor?>(cancellationToken);

            if (!string.Equals(
                    resource.Type,
                    ResourceType,
                    StringComparison.Ordinal))
            {
                return null;
            }

            var courseId = await resources.ResolveCourseIdAsync(
                resource,
                cancellationToken);

            var ownerId = await resources.ResolveOwnerIdAsync(
                resource,
                cancellationToken);

            return new ResourceDescriptor(
                resource.Type,
                resource.Id,
                courseId,
                ownerId,
                null,
                new Dictionary<string, AttributeValue>());
        }
    }
}
