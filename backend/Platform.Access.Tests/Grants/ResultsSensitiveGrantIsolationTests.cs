using Microsoft.Extensions.DependencyInjection;
using Platform.Access.Composition;
using Platform.Access.Contracts;
using Platform.Access.Domain.Constants;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Access.Infrastructure.Grants;
using Platform.Access.Infrastructure.Resources;
using Platform.Access.Tests.Support;

namespace Platform.Access.Tests.Grants;

[TestFixture]
[Property("RequirementId", "ACC-08-05")]
public sealed class ResultsSensitiveGrantIsolationTests
{
    private const string AttemptId = "attempt-9";
    private static readonly Guid AdminId = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly Guid CourseId = Guid.Parse("55555555-5555-5555-5555-555555555555");
    private static readonly SubjectRef Admin = new(AdminId.ToString("D"), AccountState.Active, SystemRole.Administrator);

    private static readonly ElevatedGrant ResultsGrant = new(
        Guid.Parse("66666666-6666-6666-6666-666666666666"),
        AdminId,
        Guid.NewGuid(),
        AccessActions.ResultsSensitiveRead.Id,
        new GrantScope(GrantScopeKind.Course, CourseId.ToString("D")),
        "incident review",
        DateTimeOffset.UtcNow.AddHours(-1),
        DateTimeOffset.UtcNow.AddHours(1),
        false);

    private static IEnumerable<ActionDefinition> AttemptActions() =>
        AccessActions.All.Where(definition => definition.Id.StartsWith("attempt.", StringComparison.Ordinal));

    [Test]
    public async Task ResultsGrant_AllowsResultsSensitiveRead()
    {
        await using var provider = BuildProvider();

        var decision = await Decide(provider, AccessActions.ResultsSensitiveRead);

        Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Allow));
        Assert.That(decision.GrantId, Is.EqualTo(ResultsGrant.Id));
    }

    [TestCaseSource(nameof(AttemptActions))]
    public async Task ResultsGrant_DoesNotUnlockAttemptAction(ActionDefinition action)
    {
        await using var provider = BuildProvider();

        var decision = await Decide(provider, action);

        Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Deny));
        Assert.That(decision.DenialReason, Is.EqualTo(AccessDenialReason.NotPermitted));
        Assert.That(decision.GrantId, Is.Null);
        Assert.That(decision.CourseId, Is.Null);
    }

    [Test]
    public async Task ResultsGrant_DoesNotBypassAttemptReviewContextualRule()
    {
        await using var allowedProvider = BuildProvider(CourseRole.Teacher, "AwaitingManualReview");
        await using var deniedProvider = BuildProvider(CourseRole.Teacher, "Submitted");

        var control = await Decide(allowedProvider, AccessActions.AttemptReview);
        var decision = await Decide(deniedProvider, AccessActions.AttemptReview);

        Assert.Multiple(() =>
        {
            Assert.That(control.Outcome, Is.EqualTo(AccessOutcome.Allow));
            Assert.That(control.GrantId, Is.Null);
            Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Deny));
            Assert.That(decision.DenialReason, Is.EqualTo(AccessDenialReason.ContextMismatch));
            Assert.That(decision.GrantId, Is.Null);
            Assert.That(decision.CourseId, Is.Null);
        });
    }

    private static ValueTask<AccessDecision> Decide(IServiceProvider provider, ActionDefinition action) =>
        provider.GetRequiredService<IAccessDecision>().DecideAsync(new AccessRequest(
            Admin,
            action.Id,
            new ResourceRef(action.ResourceType!, AttemptId),
            "grant-isolation"));

    private static ServiceProvider BuildProvider(CourseRole? courseRole = null, string status = "Submitted")
    {
        var grants = InMemoryElevatedGrantReader.Create([ResultsGrant]).Value!;
        var descriptors = new InMemoryResourceDescriptorResolver();
        var resource = new ResourceRef("attempt", AttemptId);
        descriptors.SetCourse(resource, CourseId);
        descriptors.SetOwner(resource, AdminId);
        var attempts = new FakeResourceResolver("attempt", (resource, _) =>
            ValueTask.FromResult<ResourceDescriptor?>(new ResourceDescriptor(
                "attempt",
                resource.Id,
                CourseId,
                Guid.NewGuid(),
                status,
                new Dictionary<string, AttributeValue>())));

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IMembershipReader>(new FakeMembershipReader(
            (accountId, courseId, _) => ValueTask.FromResult<CourseMembership?>(
                courseRole is not null && accountId == AdminId && courseId == CourseId
                    ? new CourseMembership(accountId, courseId, courseRole.Value, MembershipStatus.Active, new HashSet<string>())
                    : null)));
        services.AddSingleton<IResourceDescriptorResolver>(descriptors);
        services.AddSingleton<IResourceAttributeResolver>(attempts);
        services.AddSingleton<IElevatedGrantReader>(grants);
        services.AddSingleton<IElevatedGrantValidator, ElevatedGrantValidator>();
        services.AddSingleton<TimeProvider>(TimeProvider.System);
        services.AddAccessPolicy<ResultsSensitiveReadPolicy>(AccessActions.ResultsSensitiveRead.Id);
        services.AddDefaultContextualRules();
        services.AddAccessControl();
        return services.BuildServiceProvider();
    }
}
