using Platform.Access.Application.Services;
using Platform.Access.Composition;
using Platform.Access.Contracts;
using Platform.Access.Domain.Constants;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Access.Infrastructure.Development;
using Platform.Access.Infrastructure.Membership;
using Platform.Access.Infrastructure.Resources;
using Platform.Access.Tests.Support;
using Microsoft.Extensions.DependencyInjection;
using Platform.Api.Security.AccessAudit;

namespace Platform.Access.Tests.Composition;

[TestFixture]
[Property("RequirementId", "ACC-08")]
public sealed class ContextualRulesCompositionTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid ReviewAttemptId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaa1");
    private static readonly ResourceRef ReviewAttempt = new("attempt", ReviewAttemptId.ToString("D"));
    private static readonly ResourceRef StatuslessSubmitAttempt = new(
        "attempt",
        "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaa2");
    private static readonly ResourceRef StatuslessCourseReadAttempt = new(
        "attempt",
        "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaa3");
    private static readonly ResourceRef StatuslessReviewAttempt = new(
        "attempt",
        "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaa4");

    [Test]
    public async Task ACC08_ComposedAttemptCreate_UsesAvailableAssignmentAndCourseAttributes()
    {
        using var harness = CreateHarness();

        var allowed = await harness.Decide(
            AccessDevelopmentSeed.StudentA,
            AccessActions.AttemptCreate.Id,
            AccessDevelopmentSeed.AssignmentA);
        var expired = await harness.Decide(
            AccessDevelopmentSeed.StudentA,
            AccessActions.AttemptCreate.Id,
            AccessDevelopmentSeed.AssignmentExpiredA);
        var incomplete = await harness.Decide(
            AccessDevelopmentSeed.StudentA,
            AccessActions.AttemptCreate.Id,
            AccessDevelopmentSeed.AssignmentIncompleteA);

        Assert.Multiple(() =>
        {
            Assert.That(allowed.Outcome, Is.EqualTo(AccessOutcome.Allow));
            Assert.That(expired.Outcome, Is.EqualTo(AccessOutcome.Deny));
            Assert.That(expired.DenialReason, Is.EqualTo(AccessDenialReason.ContextMismatch));
            Assert.That(incomplete.Outcome, Is.EqualTo(AccessOutcome.Deny));
            Assert.That(incomplete.DenialReason, Is.EqualTo(AccessDenialReason.MissingAttribute));
        });
    }

    [Test]
    public async Task ACC08_ComposedAttemptCreate_AllowsInclusiveDeadlineAndDeniesAfterAndAtLimit()
    {
        using var harness = CreateHarness();
        var beforeDeadline = AccessDevelopmentSeed.AssignmentA with
        {
            Id = "10000000-0000-0000-0000-0000000000d0"
        };
        var atDeadline = AccessDevelopmentSeed.AssignmentA with
        {
            Id = "10000000-0000-0000-0000-0000000000d1"
        };
        var afterDeadline = AccessDevelopmentSeed.AssignmentA with
        {
            Id = "10000000-0000-0000-0000-0000000000d4"
        };
        var atLimit = AccessDevelopmentSeed.AssignmentA with
        {
            Id = "10000000-0000-0000-0000-0000000000d2"
        };
        harness.SetAssignment(beforeDeadline, deadline: Now.AddSeconds(1), attemptsUsed: 1, maxAttempts: 3);
        harness.SetAssignment(atDeadline, deadline: Now, attemptsUsed: 1, maxAttempts: 3);
        harness.SetAssignment(afterDeadline, deadline: Now.AddSeconds(-1), attemptsUsed: 1, maxAttempts: 3);
        harness.SetAssignment(atLimit, deadline: Now.AddHours(1), attemptsUsed: 3, maxAttempts: 3);

        var beforeDeadlineDecision = await harness.Decide(
            AccessDevelopmentSeed.StudentA,
            AccessActions.AttemptCreate.Id,
            beforeDeadline);
        var deadlineDecision = await harness.Decide(
            AccessDevelopmentSeed.StudentA,
            AccessActions.AttemptCreate.Id,
            atDeadline);
        var afterDeadlineDecision = await harness.Decide(
            AccessDevelopmentSeed.StudentA,
            AccessActions.AttemptCreate.Id,
            afterDeadline);
        var limitDecision = await harness.Decide(
            AccessDevelopmentSeed.StudentA,
            AccessActions.AttemptCreate.Id,
            atLimit);

        Assert.Multiple(() =>
        {
            Assert.That(beforeDeadlineDecision.Outcome, Is.EqualTo(AccessOutcome.Allow));
            Assert.That(deadlineDecision.Outcome, Is.EqualTo(AccessOutcome.Allow));
            Assert.That(afterDeadlineDecision.Outcome, Is.EqualTo(AccessOutcome.Deny));
            Assert.That(afterDeadlineDecision.DenialReason, Is.EqualTo(AccessDenialReason.ContextMismatch));
            Assert.That(limitDecision.Outcome, Is.EqualTo(AccessOutcome.Deny));
            Assert.That(limitDecision.DenialReason, Is.EqualTo(AccessDenialReason.ContextMismatch));
        });
    }

    [Test]
    public async Task ACC08_ComposedAttemptCreate_CourseStatusMustBeKnownActive()
    {
        using var harness = CreateHarness();
        var active = new ResourceRef("assignment", "10000000-0000-0000-0000-0000000000d5");
        var archived = new ResourceRef("assignment", "10000000-0000-0000-0000-0000000000d6");
        var missing = new ResourceRef("assignment", "10000000-0000-0000-0000-0000000000d7");
        var wrongType = new ResourceRef("assignment", "10000000-0000-0000-0000-0000000000d8");
        var unknown = new ResourceRef("assignment", "10000000-0000-0000-0000-0000000000d9");

        harness.SetAssignment(active, Now.AddHours(1), 0, 3, courseStatus: "Active");
        harness.SetAssignment(archived, Now.AddHours(1), 0, 3, courseStatus: "Archived");
        harness.SetAssignment(missing, Now.AddHours(1), 0, 3, includeCourseStatus: false);
        harness.SetAssignment(wrongType, Now.AddHours(1), 0, 3, courseStatus: 1);
        harness.SetAssignment(unknown, Now.AddHours(1), 0, 3, courseStatus: "Retired");

        var activeDecision = await harness.Decide(AccessDevelopmentSeed.StudentA, AccessActions.AttemptCreate.Id, active);
        var archivedDecision = await harness.Decide(AccessDevelopmentSeed.StudentA, AccessActions.AttemptCreate.Id, archived);
        var missingDecision = await harness.Decide(AccessDevelopmentSeed.StudentA, AccessActions.AttemptCreate.Id, missing);
        var wrongTypeDecision = await harness.Decide(AccessDevelopmentSeed.StudentA, AccessActions.AttemptCreate.Id, wrongType);
        var unknownDecision = await harness.Decide(AccessDevelopmentSeed.StudentA, AccessActions.AttemptCreate.Id, unknown);

        Assert.Multiple(() =>
        {
            Assert.That(activeDecision.Outcome, Is.EqualTo(AccessOutcome.Allow));
            Assert.That(archivedDecision.Outcome, Is.EqualTo(AccessOutcome.Deny));
            Assert.That(archivedDecision.DenialReason, Is.EqualTo(AccessDenialReason.ContextMismatch));
            Assert.That(missingDecision.Outcome, Is.EqualTo(AccessOutcome.Deny));
            Assert.That(missingDecision.DenialReason, Is.EqualTo(AccessDenialReason.MissingAttribute));
            Assert.That(wrongTypeDecision.Outcome, Is.EqualTo(AccessOutcome.Deny));
            Assert.That(wrongTypeDecision.DenialReason, Is.EqualTo(AccessDenialReason.MissingAttribute));
            Assert.That(unknownDecision.Outcome, Is.EqualTo(AccessOutcome.Deny));
            Assert.That(unknownDecision.DenialReason, Is.EqualTo(AccessDenialReason.ContextMismatch));
        });
    }

    [Test]
    public async Task ACC08_ComposedAttemptCreate_DeniesArchivedAssignmentAndUnavailableAssignment()
    {
        using var harness = CreateHarness();
        var archivedAssignment = new ResourceRef("assignment", "10000000-0000-0000-0000-0000000000da");
        var unavailableAssignment = new ResourceRef("assignment", "10000000-0000-0000-0000-0000000000db");

        harness.SetAssignment(
            archivedAssignment,
            Now.AddHours(1),
            attemptsUsed: 0,
            maxAttempts: 3,
            assignmentStatus: ResourceAttributeKeys.AssignmentStatuses.Archived);
        harness.SetAssignment(
            unavailableAssignment,
            Now.AddHours(1),
            attemptsUsed: 0,
            maxAttempts: 3,
            availability: ResourceAttributeKeys.AssignmentAvailabilities.Expired);

        var archivedDecision = await harness.Decide(
            AccessDevelopmentSeed.StudentA,
            AccessActions.AttemptCreate.Id,
            archivedAssignment);
        var unavailableDecision = await harness.Decide(
            AccessDevelopmentSeed.StudentA,
            AccessActions.AttemptCreate.Id,
            unavailableAssignment);

        Assert.Multiple(() =>
        {
            Assert.That(archivedDecision.Outcome, Is.EqualTo(AccessOutcome.Deny));
            Assert.That(archivedDecision.DenialReason, Is.EqualTo(AccessDenialReason.ContextMismatch));
            Assert.That(unavailableDecision.Outcome, Is.EqualTo(AccessOutcome.Deny));
            Assert.That(unavailableDecision.DenialReason, Is.EqualTo(AccessDenialReason.ContextMismatch));
        });
    }

    [Test]
    public async Task ACC08_ComposedAttemptSubmit_RequiresInProgressAttempt()
    {
        using var harness = CreateHarness();

        var inProgress = await harness.Decide(
            AccessDevelopmentSeed.StudentA,
            AccessActions.AttemptSubmit.Id,
            AccessDevelopmentSeed.AttemptA);
        var submitted = await harness.Decide(
            AccessDevelopmentSeed.StudentA,
            AccessActions.AttemptSubmit.Id,
            AccessDevelopmentSeed.AttemptSubmittedA);

        Assert.Multiple(() =>
        {
            Assert.That(inProgress.Outcome, Is.EqualTo(AccessOutcome.Allow));
            Assert.That(submitted.Outcome, Is.EqualTo(AccessOutcome.Deny));
            Assert.That(submitted.DenialReason, Is.EqualTo(AccessDenialReason.ContextMismatch));
        });
    }

    [Test]
    public async Task ACC08_ComposedCourseReadAndReview_RequireAwaitingManualReview()
    {
        using var harness = CreateHarness();
        harness.SetReviewAttempt();

        var courseRead = await harness.Decide(
            AccessDevelopmentSeed.TeacherA,
            AccessActions.AttemptReadCourse.Id,
            ReviewAttempt);
        var review = await harness.Decide(
            AccessDevelopmentSeed.AssistantA,
            AccessActions.AttemptReview.Id,
            ReviewAttempt);

        Assert.That(courseRead.Outcome, Is.EqualTo(AccessOutcome.Allow));
        Assert.That(review.Outcome, Is.EqualTo(AccessOutcome.Allow));
    }

    [Test]
    public async Task ACC08_ComposedReview_DeniesAttemptOutsideManualReviewState()
    {
        using var harness = CreateHarness();

        var decision = await harness.Decide(
            AccessDevelopmentSeed.AssistantA,
            AccessActions.AttemptReview.Id,
            AccessDevelopmentSeed.AttemptA);

        Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Deny));
        Assert.That(decision.DenialReason, Is.EqualTo(AccessDenialReason.ContextMismatch));
    }

    [Test]
    public async Task ACC08_ComposedSubmitCourseReadAndReview_DenyWhenStatusIsMissing()
    {
        using var harness = CreateHarness();
        harness.SetAttempt(StatuslessSubmitAttempt, status: null);
        harness.SetAttempt(StatuslessCourseReadAttempt, status: null);
        harness.SetAttempt(StatuslessReviewAttempt, status: null);

        var submit = await harness.Decide(
            AccessDevelopmentSeed.StudentA,
            AccessActions.AttemptSubmit.Id,
            StatuslessSubmitAttempt);
        var courseRead = await harness.Decide(
            AccessDevelopmentSeed.TeacherA,
            AccessActions.AttemptReadCourse.Id,
            StatuslessCourseReadAttempt);
        var review = await harness.Decide(
            AccessDevelopmentSeed.AssistantA,
            AccessActions.AttemptReview.Id,
            StatuslessReviewAttempt);

        Assert.Multiple(() =>
        {
            Assert.That(submit.Outcome, Is.EqualTo(AccessOutcome.Deny));
            Assert.That(submit.DenialReason, Is.EqualTo(AccessDenialReason.MissingAttribute));
            Assert.That(courseRead.Outcome, Is.EqualTo(AccessOutcome.Deny));
            Assert.That(courseRead.DenialReason, Is.EqualTo(AccessDenialReason.MissingAttribute));
            Assert.That(review.Outcome, Is.EqualTo(AccessOutcome.Deny));
            Assert.That(review.DenialReason, Is.EqualTo(AccessDenialReason.MissingAttribute));
        });
    }

    [Test]
    public async Task ACC08_ComposedCourseRead_DeniesWrongAttemptStatus()
    {
        using var harness = CreateHarness();

        var decision = await harness.Decide(
            AccessDevelopmentSeed.TeacherA,
            AccessActions.AttemptReadCourse.Id,
            AccessDevelopmentSeed.AttemptA);

        Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Deny));
        Assert.That(decision.DenialReason, Is.EqualTo(AccessDenialReason.ContextMismatch));
    }

    private static Harness CreateHarness()
    {
        var memberships = new InMemoryMembershipReader();
        var resources = new InMemoryResourceDescriptorResolver();
        Assert.That(AccessDevelopmentSeed.Populate(memberships, resources).Error, Is.Null);
        var attributeResolvers = AccessDevelopmentSeed.CreateAttributeResolvers().RequireValue();
        var services = new ServiceCollection();
        services.AddSingleton<IMembershipReader>(memberships);
        services.AddSingleton<IResourceDescriptorResolver>(resources);
        services.AddSingleton<IResourceOwnershipResolver>(resources);
        foreach (var resolver in attributeResolvers)
        {
            services.AddSingleton<IResourceAttributeResolver>(resolver);
        }

        services.AddSingleton<TimeProvider>(new ManualTimeProvider(Now));
        services.AddDefaultContextualRules();
        services.AddAccessControl();
        var provider = services.BuildServiceProvider();

        return new Harness(
            provider,
            resources,
            attributeResolvers.Single(resolver => resolver.ResourceType == "assignment"),
            attributeResolvers.Single(resolver => resolver.ResourceType == "attempt"));
    }

    [Test]
    public async Task ACC08_ChangedContextualPolicies_IncludeExpectedVersionInDenialAudit()
    {
        using var harness = CreateHarness();
        var mapper = new AccessDeniedAuditMapper();
        var cases = new (Guid AccountId, string Action, ResourceRef Resource, string Version, AccessDenialReason Reason)[]
        {
            (AccessDevelopmentSeed.StudentA, AccessActions.AttemptCreate.Id, AccessDevelopmentSeed.AssignmentExpiredA, "v2", AccessDenialReason.ContextMismatch),
            (AccessDevelopmentSeed.TeacherA, AccessActions.AssignmentManage.Id, AccessDevelopmentSeed.AssignmentArchivedCourse, "v2", AccessDenialReason.ContextMismatch),
            (AccessDevelopmentSeed.StudentA, AccessActions.AttemptSubmit.Id, AccessDevelopmentSeed.AttemptSubmittedA, "v1", AccessDenialReason.ContextMismatch),
            (AccessDevelopmentSeed.StudentB, AccessActions.LabRead.Id, AccessDevelopmentSeed.LabB, "v2", AccessDenialReason.NotPermitted)
        };
        foreach (var (accountId, action, resource, version, reason) in cases)
        {
            var decision = await harness.Decide(accountId, action, resource);
            var request = new AccessRequest(new SubjectRef(accountId.ToString("D"), AccountState.Active),
                action, resource, decision.CorrelationId);
            var draft = mapper.CreateDraft(request, decision).RequireValue();
            var context = mapper.CreateContext(request, decision).RequireValue();

            Assert.Multiple(() =>
            {
                Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Deny), action);
                Assert.That(decision.DenialReason, Is.EqualTo(reason), action);
                Assert.That(decision.PolicyVersion, Is.EqualTo(version), action);
                Assert.That(draft.Details!["policyVersion"], Is.EqualTo(version), action);
                Assert.That(context.CorrelationId, Is.EqualTo(decision.CorrelationId), action);
            });
        }
    }

    private sealed class Harness(
        ServiceProvider provider,
        InMemoryResourceDescriptorResolver resources,
        InMemoryResourceAttributeResolver assignments,
        InMemoryResourceAttributeResolver attempts) : IDisposable
    {
        public async Task<AccessDecision> Decide(Guid accountId, string action, ResourceRef resource) =>
            await provider.GetRequiredService<IAccessDecision>().DecideAsync(
                new AccessRequest(
                    new SubjectRef(accountId.ToString("D"), AccountState.Active),
                    action,
                    resource,
                    "contextual-composition"));

        public void SetAssignment(
            ResourceRef resource,
            DateTimeOffset deadline,
            int attemptsUsed,
            int maxAttempts,
            bool archived = false,
            object? courseStatus = null,
            bool includeCourseStatus = true,
            string assignmentStatus = ResourceAttributeKeys.AssignmentStatuses.Active,
            string availability = ResourceAttributeKeys.AssignmentAvailabilities.Available)
        {
            resources.SetCourse(resource, AccessDevelopmentSeed.CourseA);
            resources.SetOwner(resource, AccessDevelopmentSeed.StudentA);
            var attributes = new Dictionary<string, AttributeValue>(StringComparer.Ordinal)
            {
                [ResourceAttributeKeys.Availability] = AttributeValue.Of(availability),
                [ResourceAttributeKeys.LaboratoryStatus] = AttributeValue.Of(ResourceAttributeKeys.LaboratoryStatuses.Draft),
                [ResourceAttributeKeys.DueAtUtc] = AttributeValue.Of(deadline),
                [ResourceAttributeKeys.AttemptsUsed] = AttributeValue.Of(attemptsUsed),
                [ResourceAttributeKeys.MaxAttempts] = AttributeValue.Of(maxAttempts)
            };
            if (includeCourseStatus)
            {
                var status = courseStatus ?? (archived
                    ? ResourceAttributeKeys.CourseStatuses.Archived
                    : ResourceAttributeKeys.CourseStatuses.Active);
                attributes[ResourceAttributeKeys.CourseStatus] = AttributeValue.Of(status);
            }

            assignments.Set(new ResourceDescriptor(
                resource.Type,
                resource.Id,
                AccessDevelopmentSeed.CourseA,
                AccessDevelopmentSeed.StudentA,
                assignmentStatus,
                attributes));
        }

        public void SetReviewAttempt()
        {
            resources.SetCourse(ReviewAttempt, AccessDevelopmentSeed.CourseA);
            resources.SetOwner(ReviewAttempt, AccessDevelopmentSeed.StudentA);
            attempts.Set(new ResourceDescriptor(
                ReviewAttempt.Type,
                ReviewAttempt.Id,
                AccessDevelopmentSeed.CourseA,
                AccessDevelopmentSeed.StudentA,
                ResourceAttributeKeys.AttemptStatuses.AwaitingManualReview,
                new Dictionary<string, AttributeValue>(StringComparer.Ordinal)
                {
                    [ResourceAttributeKeys.CourseStatus] = AttributeValue.Of(
                        ResourceAttributeKeys.CourseStatuses.Active)
                }));
        }

        public void SetAttempt(ResourceRef resource, string? status)
        {
            resources.SetCourse(resource, AccessDevelopmentSeed.CourseA);
            resources.SetOwner(resource, AccessDevelopmentSeed.StudentA);
            attempts.Set(new ResourceDescriptor(
                resource.Type,
                resource.Id,
                AccessDevelopmentSeed.CourseA,
                AccessDevelopmentSeed.StudentA,
                status,
                new Dictionary<string, AttributeValue>(StringComparer.Ordinal)
                {
                    [ResourceAttributeKeys.CourseStatus] = AttributeValue.Of(
                        ResourceAttributeKeys.CourseStatuses.Active)
                }));
        }

        public void Dispose() => provider.Dispose();
    }
}
