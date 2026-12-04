using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Platform.Access.Composition;
using Platform.Access.Contracts;
using Platform.Access.Domain.Constants;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Access.Infrastructure.Development;
using Platform.Access.Infrastructure.Membership;
using Platform.Access.Infrastructure.Policies;
using Platform.Access.Infrastructure.Resources;
using Platform.Access.Tests.Support;
using Platform.Api.Modules.Access.Api;
using Platform.Api.Modules.Access.Integration;

namespace Platform.Access.Tests;


[TestFixture]
[Property("RequirementId", "ACC-08")]
public sealed class DevelopmentSourcesRegistrationTests
{
    [TestCase("Production")]
    [TestCase("Staging")]
    [TestCase("Testing")]
    public void ACC08_FlagOutsideDevelopment_RegistersNothing(string environmentName)
    {
        var services = new ServiceCollection();

        services.AddAccessDevelopmentSources(Env(environmentName), Config("true"));

        Assert.That(services, Is.Empty);
    }

    [TestCase("false")]
    [TestCase("0")]
    [TestCase("yes")]
    [TestCase("")]
    public void ACC08_DevelopmentWithoutExplicitTrue_RegistersNothing(string flag)
    {
        var services = new ServiceCollection();

        services.AddAccessDevelopmentSources(Env("Development"), Config(flag));

        Assert.That(services, Is.Empty);
    }

    [Test]
    public void ACC08_DevelopmentWithoutFlagKey_RegistersNothing()
    {
        var services = new ServiceCollection();

        services.AddAccessDevelopmentSources(Env("Development"), Config(null));

        Assert.That(services, Is.Empty);
    }

    [Test]
    public void ACC08_DevelopmentWithFlag_RegistersSeededSources()
    {
        var services = new ServiceCollection();

        services.AddAccessDevelopmentSources(Env("Development"), Config("true"));
        using var provider = services.BuildServiceProvider();

        var memberships = provider.GetRequiredService<IMembershipReader>();
        var descriptors = provider.GetRequiredService<IResourceDescriptorResolver>();
        var owners = provider.GetRequiredService<IResourceOwnershipResolver>();

        Assert.That(memberships, Is.InstanceOf<InMemoryMembershipReader>());
        Assert.That(descriptors, Is.InstanceOf<InMemoryResourceDescriptorResolver>());


        Assert.That(owners, Is.SameAs(descriptors));


        var attributeTypes = provider.GetServices<IResourceAttributeResolver>()
            .Select(resolver => resolver.ResourceType)
            .ToArray();
        Assert.That(attributeTypes, Is.EquivalentTo(new[] { "laboratory", "assignment", "attempt" }));
    }

    [Test]
    public void ACC08_ProductionHost_UsesEmptySourcesEvenWithFlag()
    {
        var services = new ServiceCollection();

        services.AddAccessDevelopmentSources(Env("Production"), Config("true"));
        services.AddAccessControl();
        using var provider = services.BuildServiceProvider();

        Assert.That(provider.GetRequiredService<IMembershipReader>(), Is.InstanceOf<EmptyMembershipReader>());
        Assert.That(
            provider.GetRequiredService<IResourceDescriptorResolver>(),
            Is.InstanceOf<EmptyResourceDescriptorResolver>());
        Assert.That(provider.GetService<IResourceOwnershipResolver>(), Is.Null);
        Assert.That(provider.GetServices<IResourceAttributeResolver>(), Is.Empty);
    }

    [Test]
    public void ACC08_AlreadyRegisteredMembershipReader_IsNotReplaced()
    {

        var real = new InMemoryMembershipReader();
        var services = new ServiceCollection();
        services.AddSingleton<IMembershipReader>(real);

        services.AddAccessDevelopmentSources(Env("Development"), Config("true"));
        using var provider = services.BuildServiceProvider();

        Assert.That(provider.GetRequiredService<IMembershipReader>(), Is.SameAs(real));
    }

    [Test]
    public void ACC08_AssistantDelegationSet_IsFrozenAndSnapshotBased()
    {
        var memberships = new InMemoryMembershipReader();
        var delegated = new HashSet<string>(StringComparer.Ordinal)
        {
            "lab.read",
            "attempt.read.course",
            "attempt.review",
            "audit.events.read"
        };

        memberships.Set(new CourseMembership(
            Guid.Parse("77777777-7777-7777-7777-777777777777"),
            AccessDevelopmentSeed.CourseOib2026,
            CourseRole.Assistant,
            MembershipStatus.Active,
            delegated));

        delegated.Clear();
        delegated.Add("attempt.submit");

        var membership = memberships.GetAsync(
            Guid.Parse("77777777-7777-7777-7777-777777777777"),
            AccessDevelopmentSeed.CourseOib2026,
            CancellationToken.None).AsTask().GetAwaiter().GetResult();

        Assert.That(membership, Is.Not.Null);
        Assert.That(membership!.DelegatedActions, Is.EquivalentTo(new[]
        {
            "lab.read",
            "attempt.read.course",
            "attempt.review",
            "audit.events.read"
        }));
        Assert.That(membership.DelegatedActions, Has.Count.EqualTo(4));
    }

    [TestCase("attribute")]
    [TestCase("descriptor")]
    [TestCase("ownership")]
    public void ACC08_DevelopmentSeed_RejectsExistingResourceSources(string source)
    {
        var services = new ServiceCollection();
        var resources = new InMemoryResourceDescriptorResolver();

        switch (source)
        {
            case "attribute":
                services.AddSingleton<IResourceAttributeResolver>(
                    InMemoryResourceAttributeResolver.Create("attempt").RequireValue());
                break;
            case "descriptor":
                services.AddSingleton<IResourceDescriptorResolver>(resources);
                break;
            case "ownership":
                services.AddSingleton<IResourceOwnershipResolver>(resources);
                break;
            default:
                Assert.Fail($"Unknown test resource source: {source}");
                break;
        }

        var count = services.Count;
        var error = services.TryAddAccessDevelopmentSources(Env("Development"), Config("true")).Error;

        Assert.That(error?.Code, Is.EqualTo(AccessErrorCode.InvalidConfiguration));
        Assert.That(error?.Message, Does.Contain("Disable Access:DevelopmentSources"));
        Assert.That(services.Count, Is.EqualTo(count));

        // The host uses the fluent API, so it must surface the same error during preflight.
        services.AddAccessDevelopmentSources(Env("Development"), Config("true"));
        services.AddAccessControl();
        using var provider = services.BuildServiceProvider();
        Assert.That(provider.ValidateAccessConfiguration().Error, Is.EqualTo(error));
    }

    [Test]
    public void ACC08_DevelopmentSeed_WithAcc04Resolver_RejectsStartupWithoutRegisteringSeed()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IResourceDescriptorResolver>(new EmptyResourceDescriptorResolver());
        services.AddSingleton<AttemptResourceAttributeResolver>();
        services.AddSingleton<IResourceAttributeResolver>(
            provider => provider.GetRequiredService<AttemptResourceAttributeResolver>());
        Assert.That(services.AddAttemptResourceResolution(), Is.True);

        services.AddAccessDevelopmentSources(Env("Development"), Config("true"));
        services.AddAccessControl();
        using var provider = services.BuildServiceProvider();

        var error = provider.ValidateAccessConfiguration().Error;

        Assert.Multiple(() =>
        {
            Assert.That(error?.Code, Is.EqualTo(AccessErrorCode.InvalidConfiguration));
            Assert.That(error?.Message, Does.Contain("Development resource sources cannot be combined"));
            Assert.That(provider.GetRequiredService<IMembershipReader>(), Is.InstanceOf<EmptyMembershipReader>());
            Assert.That(services.Any(descriptor =>
                descriptor.ImplementationInstance is InMemoryMembershipReader or
                    InMemoryResourceDescriptorResolver or InMemoryResourceAttributeResolver), Is.False);
        });
    }

    [Test]
    public void ACC08_RequiredResolverActivationFailure_ReturnsTypedDependencyFailure()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IResourceDescriptorResolver, ResolverWithUnavailableDependency>();
        services.AddAccessControl();
        using var provider = services.BuildServiceProvider();

        var error = provider.ValidateAccessConfiguration().Error;

        Assert.That(error?.Code, Is.EqualTo(AccessErrorCode.DependencyFailure));
    }

    private sealed class ResolverWithUnavailableDependency : IResourceDescriptorResolver
    {
        public ResolverWithUnavailableDependency(UnavailableResolverDependency dependency)
        {
        }

        public ValueTask<Guid?> ResolveCourseIdAsync(
            ResourceRef resource,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<Guid?>(null);
    }

    private sealed class UnavailableResolverDependency
    {
    }

    [Test]
    public void ACC08_NullArguments_AreRejected()
    {
        var services = new ServiceCollection();

        Assert.That(services.TryAddAccessDevelopmentSources(null!, Config("true")).Error?.Code,
            Is.EqualTo(AccessErrorCode.InvalidInput));
        Assert.That(services.TryAddAccessDevelopmentSources(Env("Development"), null!).Error?.Code,
            Is.EqualTo(AccessErrorCode.InvalidInput));
        Assert.That(AccessDevelopmentServiceCollectionExtensions.TryAddAccessDevelopmentSources(
            null!, Env("Development"), Config("true")).Error?.Code, Is.EqualTo(AccessErrorCode.InvalidInput));
    }

    private static IHostEnvironment Env(string name) => new FakeEnvironment(name);

    private static IConfiguration Config(string? flag) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(
                flag is null
                    ? new Dictionary<string, string?>()
                    : new Dictionary<string, string?>
                    {
                        [AccessDevelopmentServiceCollectionExtensions.DevelopmentSourcesKey] = flag
                    })
            .Build();

    private sealed class FakeEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "Platform.Access.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}


[TestFixture]
[Property("RequirementId", "ACC-08")]
public sealed class DevelopmentSeedDecisionTests
{
    private EngineFixture fixture = null!;
    private InMemoryMembershipReader memberships = null!;
    private InMemoryResourceDescriptorResolver resources = null!;

    [SetUp]
    public void SetUp()
    {
        memberships = new InMemoryMembershipReader();
        resources = new InMemoryResourceDescriptorResolver();
        Assert.That(AccessDevelopmentSeed.Populate(memberships, resources).Error, Is.Null);

        fixture = new EngineFixture();
        foreach (var definition in CourseRolePolicies.All)
        {
            fixture.WithPolicy(
                definition.Action.Id,
                new CourseRoleAccessPolicy(definition, memberships, resources));
        }
    }

    [Test]
    public async Task ACC08_StudentReadsOwnAttempt_Allow()
    {
        var decision = await Decide(AccessDevelopmentSeed.StudentA, "attempt.read", AccessDevelopmentSeed.AttemptA);

        Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Allow));
    }

    [Test]
    public async Task ACC08_StudentSubmitsOwnAttempt_Allow()
    {
        var decision = await Decide(AccessDevelopmentSeed.StudentA, "attempt.submit", AccessDevelopmentSeed.AttemptA);

        Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Allow));
    }

    [Test]
    public async Task ACC08_StudentCreatesAttemptOnAssignmentOfOwnCourse_Allow()
    {
        var decision = await Decide(AccessDevelopmentSeed.StudentA, "attempt.create", AccessDevelopmentSeed.AssignmentA);

        Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Allow));
    }

    [Test]
    public async Task ACC08_StudentReadsAttemptOfAnotherCourse_Deny()
    {
        var decision = await Decide(AccessDevelopmentSeed.StudentA, "attempt.read", AccessDevelopmentSeed.AttemptB);

        Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Deny));
    }

    [Test]
    public async Task ACC08_StudentReadsAttemptOfClassmateInSameCourse_Deny()
    {

        var decision = await Decide(
            AccessDevelopmentSeed.StudentA,
            "attempt.read",
            AccessDevelopmentSeed.AttemptOfFormerStudentA);

        Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Deny));
    }

    [Test]
    public async Task ACC08_StudentSubmitsAttemptOfClassmateInSameCourse_Deny()
    {
        var decision = await Decide(
            AccessDevelopmentSeed.StudentA,
            "attempt.submit",
            AccessDevelopmentSeed.AttemptOfFormerStudentA);

        Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Deny));
    }

    [Test]
    public async Task ACC08_StudentOfAnotherCourseReadsAttempt_Deny()
    {
        var otherCourseStudent = Guid.Parse("90000000-0000-0000-0000-000000000001");
        memberships.Set(new CourseMembership(
            otherCourseStudent,
            AccessDevelopmentSeed.CourseWeb2026,
            CourseRole.Student,
            MembershipStatus.Active,
            new HashSet<string>(StringComparer.Ordinal)));

        var decision = await Decide(otherCourseStudent, "attempt.read", AccessDevelopmentSeed.AttemptA);

        Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Deny));
    }

    [Test]
    public async Task ACC08_StudentNotEnrolledCreatesAttempt_Deny()
    {
        var notEnrolledStudent = Guid.Parse("90000000-0000-0000-0000-000000000002");
        var decision = await Decide(notEnrolledStudent, "attempt.create", AccessDevelopmentSeed.AssignmentA);

        Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Deny));
    }

    [Test]
    public async Task ACC08_TeacherReadsAttemptsOfOwnCourse_Allow()
    {
        var decision = await Decide(AccessDevelopmentSeed.TeacherA, "attempt.read.course", AccessDevelopmentSeed.AttemptA);

        Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Allow));
    }

    [Test]
    public async Task ACC08_TeacherOfAnotherCourseReadsAttempts_Deny()
    {
        var decision = await Decide(AccessDevelopmentSeed.TeacherB, "attempt.read.course", AccessDevelopmentSeed.AttemptA);

        Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Deny));
    }

    [Test]
    public async Task ACC08_TeacherUsesStudentOnlyAction_Deny()
    {
        var decision = await Decide(AccessDevelopmentSeed.TeacherA, "attempt.read", AccessDevelopmentSeed.AttemptA);

        Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Deny));
    }

    [Test]
    public async Task ACC08_AssistantWithDelegatedAction_Allow()
    {
        var decision = await Decide(AccessDevelopmentSeed.AssistantA, "attempt.read.course", AccessDevelopmentSeed.AttemptA);

        Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Allow));
    }

    [Test]
    public async Task ACC08_AssistantWithoutDelegatedAction_Deny()
    {
        memberships.Set(new CourseMembership(
            AccessDevelopmentSeed.AssistantA,
            AccessDevelopmentSeed.CourseA,
            CourseRole.Assistant,
            MembershipStatus.Active,
            new HashSet<string>(StringComparer.Ordinal)));

        var denied = await Decide(
            AccessDevelopmentSeed.AssistantA,
            AccessActions.AttemptReview.Id,
            AccessDevelopmentSeed.AttemptA);

        memberships.Set(new CourseMembership(
            AccessDevelopmentSeed.AssistantA,
            AccessDevelopmentSeed.CourseA,
            CourseRole.Assistant,
            MembershipStatus.Active,
            new HashSet<string>(StringComparer.Ordinal) { AccessActions.AttemptReview.Id }));

        var allowed = await Decide(
            AccessDevelopmentSeed.AssistantA,
            AccessActions.AttemptReview.Id,
            AccessDevelopmentSeed.AttemptA);

        Assert.Multiple(() =>
        {
            Assert.That(denied.Outcome, Is.EqualTo(AccessOutcome.Deny));
            Assert.That(allowed.Outcome, Is.EqualTo(AccessOutcome.Allow));
        });
    }

    [Test]
    public async Task ACC08_AssistantDelegatedReview_IsLimitedToDelegatedActionAndCourse()
    {
        memberships.Set(new CourseMembership(
            AccessDevelopmentSeed.AssistantA,
            AccessDevelopmentSeed.CourseA,
            CourseRole.Assistant,
            MembershipStatus.Active,
            new HashSet<string>(StringComparer.Ordinal)
            {
                AccessActions.AttemptReview.Id
            }));

        var assistantInOtherCourse = new CourseMembership(
            AccessDevelopmentSeed.AssistantA,
            AccessDevelopmentSeed.CourseB,
            CourseRole.Assistant,
            MembershipStatus.Active,
            new HashSet<string>(StringComparer.Ordinal));
        Assert.That(memberships.Set(assistantInOtherCourse).Error, Is.Null);

        var allowed = await Decide(
            AccessDevelopmentSeed.AssistantA,
            AccessActions.AttemptReview.Id,
            AccessDevelopmentSeed.AttemptAwaitingReviewA);
        var wrongAction = await Decide(
            AccessDevelopmentSeed.AssistantA,
            AccessActions.AttemptReadCourse.Id,
            AccessDevelopmentSeed.AttemptAwaitingReviewA);
        var wrongCourse = await Decide(
            AccessDevelopmentSeed.AssistantA,
            AccessActions.AttemptReview.Id,
            AccessDevelopmentSeed.AttemptB);
        Assert.That(memberships.Set(assistantInOtherCourse with
        {
            DelegatedActions = new HashSet<string>(StringComparer.Ordinal) { AccessActions.AttemptReview.Id }
        }).Error, Is.Null);
        var allowedInOtherCourse = await Decide(
            AccessDevelopmentSeed.AssistantA,
            AccessActions.AttemptReview.Id,
            AccessDevelopmentSeed.AttemptB);

        Assert.Multiple(() =>
        {
            Assert.That(allowed.Outcome, Is.EqualTo(AccessOutcome.Allow));
            Assert.That(wrongAction.DenialReason, Is.EqualTo(AccessDenialReason.PolicyDenied));
            Assert.That(wrongCourse.Outcome, Is.EqualTo(AccessOutcome.Deny));
            Assert.That(wrongCourse.DenialReason, Is.EqualTo(AccessDenialReason.PolicyDenied));
            Assert.That(allowedInOtherCourse.Outcome, Is.EqualTo(AccessOutcome.Allow));
        });
    }

    [Test]
    public async Task ACC08_StudentWhoLeftTheCourseReadsOwnAttempt_Deny()
    {
        var decision = await Decide(
            AccessDevelopmentSeed.FormerStudentA,
            "attempt.read",
            AccessDevelopmentSeed.AttemptOfFormerStudentA);

        Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Deny));
    }

    [Test]
    public async Task ACC08_SeedMatchesAgreedAccountAndCourseMatrix()
    {
        var oibTeacher = await memberships.GetAsync(
            AccessDevelopmentSeed.TeacherA,
            AccessDevelopmentSeed.CourseOib2026);
        var oibAssistant = await memberships.GetAsync(
            AccessDevelopmentSeed.AssistantA,
            AccessDevelopmentSeed.CourseOib2026);
        var oibStudentB = await memberships.GetAsync(
            AccessDevelopmentSeed.StudentB,
            AccessDevelopmentSeed.CourseOib2026);
        var blockedStudent = await memberships.GetAsync(
            AccessDevelopmentSeed.BlockedStudentA,
            AccessDevelopmentSeed.CourseOib2026);
        var formerStudent = await memberships.GetAsync(
            AccessDevelopmentSeed.FormerStudentA,
            AccessDevelopmentSeed.CourseOib2026);
        var webTeacher = await memberships.GetAsync(
            AccessDevelopmentSeed.TeacherB,
            AccessDevelopmentSeed.CourseWeb2026);
        var webStudent = await memberships.GetAsync(
            AccessDevelopmentSeed.StudentB,
            AccessDevelopmentSeed.CourseWeb2026);
        var archivedTeacher = await memberships.GetAsync(
            AccessDevelopmentSeed.TeacherA,
            AccessDevelopmentSeed.CourseOib2025);
        var archivedStudent = await memberships.GetAsync(
            AccessDevelopmentSeed.StudentA,
            AccessDevelopmentSeed.CourseOib2025);
        var administratorMemberships = new[]
        {
            await memberships.GetAsync(AccessDevelopmentSeed.Administrator, AccessDevelopmentSeed.CourseOib2026),
            await memberships.GetAsync(AccessDevelopmentSeed.Administrator, AccessDevelopmentSeed.CourseWeb2026),
            await memberships.GetAsync(AccessDevelopmentSeed.Administrator, AccessDevelopmentSeed.CourseOib2025)
        };
        var descriptors = AccessDevelopmentSeed.CreateDescriptors();
        var archivedAssignment = descriptors.Single(
            descriptor => descriptor.Id == AccessDevelopmentSeed.AssignmentArchivedCourse.Id);
        var historicalAttempt = descriptors.Single(
            descriptor => descriptor.Id == AccessDevelopmentSeed.HistoricalAttemptOib2025.Id);

        Assert.Multiple(() =>
        {
            Assert.That(AccessDevelopmentSeed.CourseOib2026,
                Is.EqualTo(Guid.Parse("21000000-0000-0000-0000-000000000001")));
            Assert.That(AccessDevelopmentSeed.CourseWeb2026,
                Is.EqualTo(Guid.Parse("21000000-0000-0000-0000-000000000002")));
            Assert.That(AccessDevelopmentSeed.CourseOib2025,
                Is.EqualTo(Guid.Parse("21000000-0000-0000-0000-000000000003")));
            Assert.That(oibTeacher?.Role, Is.EqualTo(CourseRole.Teacher));
            Assert.That(oibAssistant?.Role, Is.EqualTo(CourseRole.Assistant));
            Assert.That(oibStudentB?.Role, Is.EqualTo(CourseRole.Student));
            Assert.That(blockedStudent?.Role, Is.EqualTo(CourseRole.Student));
            Assert.That(blockedStudent?.Status, Is.EqualTo(MembershipStatus.Active));
            Assert.That(formerStudent?.Status, Is.EqualTo(MembershipStatus.Left));
            Assert.That(webTeacher?.Role, Is.EqualTo(CourseRole.Teacher));
            Assert.That(webStudent?.Role, Is.EqualTo(CourseRole.Student));
            Assert.That(archivedTeacher?.Role, Is.EqualTo(CourseRole.Teacher));
            Assert.That(archivedStudent?.Role, Is.EqualTo(CourseRole.Student));
            Assert.That(administratorMemberships, Is.All.Null);
            Assert.That(archivedAssignment.CourseId, Is.EqualTo(AccessDevelopmentSeed.CourseOib2025));
            Assert.That(
                archivedAssignment.Attributes[ResourceAttributeKeys.CourseStatus].Value,
                Is.EqualTo(ResourceAttributeKeys.CourseStatuses.Archived));
            Assert.That(historicalAttempt.CourseId, Is.EqualTo(AccessDevelopmentSeed.CourseOib2025));
            Assert.That(historicalAttempt.Status, Is.EqualTo(ResourceAttributeKeys.AttemptStatuses.Completed));
            Assert.That(
                historicalAttempt.Attributes[ResourceAttributeKeys.CourseStatus].Value,
                Is.EqualTo(ResourceAttributeKeys.CourseStatuses.Archived));
        });
    }

    [Test]
    public async Task ACC08_ArchivedCourseKeepsHistoricalAttemptReadable()
    {
        var historicalRead = await Decide(
            AccessDevelopmentSeed.StudentA,
            AccessActions.AttemptRead.Id,
            AccessDevelopmentSeed.HistoricalAttemptOib2025);

        Assert.That(historicalRead.Outcome, Is.EqualTo(AccessOutcome.Allow));
    }

    [Test]
    public async Task ACC08_LabDraftManagement_OnlyTeacherOfThatCourse()
    {
        var teacher = await Decide(AccessDevelopmentSeed.TeacherA, "lab.draft.manage", AccessDevelopmentSeed.LabA);
        var otherTeacher = await Decide(AccessDevelopmentSeed.TeacherB, "lab.draft.manage", AccessDevelopmentSeed.LabA);
        var student = await Decide(AccessDevelopmentSeed.StudentA, "lab.draft.manage", AccessDevelopmentSeed.LabA);

        Assert.Multiple(() =>
        {
            Assert.That(teacher.Outcome, Is.EqualTo(AccessOutcome.Allow));
            Assert.That(otherTeacher.Outcome, Is.EqualTo(AccessOutcome.Deny));
            Assert.That(student.Outcome, Is.EqualTo(AccessOutcome.Deny));
        });
    }

    [Test]
    public async Task ACC08_ResourceMissingFromSeed_Deny()
    {
        var unknown = new ResourceRef("attempt", "20000000-0000-0000-0000-0000000000ff");

        var decision = await Decide(AccessDevelopmentSeed.StudentA, "attempt.read", unknown);

        Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Deny));
    }

    [Test]
    public async Task ACC08_AccountWithoutAnyMembership_Deny()
    {
        var decision = await Decide(Guid.NewGuid(), "lab.read", AccessDevelopmentSeed.LabA);

        Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Deny));
    }

    [Test]
    public async Task ACC08_BlockedAccountWithValidMembership_Deny()
    {
        var decision = await Decide(
            AccessDevelopmentSeed.BlockedStudentA,
            "attempt.read",
            AccessDevelopmentSeed.AttemptA,
            AccountState.Blocked);

        Assert.Multiple(() =>
        {
            Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Deny));
            Assert.That(decision.DenialReason, Is.EqualTo(AccessDenialReason.AccountNotActive));
        });
    }

    [Test]
    public async Task ACC08_EverySeededResource_HasACourse()
    {
        foreach (var resource in AccessDevelopmentSeed.AllResources)
        {
            var courseId = await resources.ResolveCourseIdAsync(resource);

            Assert.That(courseId, Is.Not.Null, $"{resource.Type}:{resource.Id} nema kurs u seed-u");
        }
    }

    private async Task<AccessDecision> Decide(
        Guid account,
        string action,
        ResourceRef resource,
        AccountState state = AccountState.Active)
    {
        var request = AccessRequestBuilder.Default()
            .WithSubject(new SubjectRef(account.ToString("D"), state))
            .WithAction(action)
            .WithResource(resource)
            .Build();

        return await fixture.Engine().DecideAsync(request);
    }
}
