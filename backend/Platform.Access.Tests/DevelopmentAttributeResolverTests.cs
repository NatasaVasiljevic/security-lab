using Platform.Access.Contracts;
using Platform.Access.Domain.Constants;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Access.Infrastructure.Development;
using Platform.Access.Infrastructure.Guards;
using Platform.Access.Infrastructure.Membership;
using Platform.Access.Infrastructure.Resources;
using Platform.Access.Tests.Support;

namespace Platform.Access.Tests;

[TestFixture]
[Property("RequirementId", "ACC-08")]
public sealed class InMemoryResourceAttributeResolverTests
{
    private static readonly Guid Course = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");

    [Test]
    public async Task ACC08_KnownResource_ReturnsDescriptor()
    {
        var resolver = InMemoryResourceAttributeResolver.Create("attempt").RequireValue();
        Assert.That(resolver.Set(Descriptor("attempt", "a-1", status: "InProgress")).Error, Is.Null);

        var descriptor = await resolver.ResolveAsync(new ResourceRef("attempt", "a-1"), CancellationToken.None);

        Assert.That(descriptor, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(descriptor!.Type, Is.EqualTo("attempt"));
            Assert.That(descriptor.Id, Is.EqualTo("a-1"));
            Assert.That(descriptor.CourseId, Is.EqualTo(Course));
            Assert.That(descriptor.Status, Is.EqualTo("InProgress"));
        });
    }

    [Test]
    public async Task ACC08_UnknownResource_ReturnsNull()
    {
        var resolver = InMemoryResourceAttributeResolver.Create("attempt").RequireValue();

        var descriptor = await resolver.ResolveAsync(new ResourceRef("attempt", "nema-ga"), CancellationToken.None);

        Assert.That(descriptor, Is.Null);
    }

    [Test]
    public async Task ACC08_ResourceOfAnotherType_ReturnsNull()
    {
        var resolver = InMemoryResourceAttributeResolver.Create("attempt").RequireValue();
        Assert.That(resolver.Set(Descriptor("attempt", "same-id")).Error, Is.Null);

        var descriptor = await resolver.ResolveAsync(new ResourceRef("laboratory", "same-id"), CancellationToken.None);

        Assert.That(descriptor, Is.Null);
    }

    [Test]
    public void ACC08_DescriptorOfAnotherType_IsRejected()
    {
        var resolver = InMemoryResourceAttributeResolver.Create("attempt").RequireValue();

        Assert.That(resolver.Set(Descriptor("laboratory", "lab-1")).Error?.Code, Is.EqualTo(AccessErrorCode.InvalidInput));
    }

    [TestCase("")]
    [TestCase("   ")]
    public void ACC08_EmptyResourceType_IsRejected(string resourceType)
    {
        Assert.That(InMemoryResourceAttributeResolver.Create(resourceType).Error?.Code, Is.EqualTo(AccessErrorCode.InvalidConfiguration));
    }

    [Test]
    public async Task ACC08_ChangingSourceAttributesAfterSet_DoesNotChangeResolvedDescriptor()
    {
        var source = new Dictionary<string, AttributeValue>
        {
            ["MaxAttempts"] = AttributeValue.Of(3)
        };
        var resolver = InMemoryResourceAttributeResolver.Create("assignment").RequireValue();
        Assert.That(resolver.Set(new ResourceDescriptor("assignment", "as-1", Course, null, "Active", source)).Error, Is.Null);

        source["MaxAttempts"] = AttributeValue.Of(99);
        source["Injected"] = AttributeValue.Of("x");
        var descriptor = await resolver.ResolveAsync(new ResourceRef("assignment", "as-1"), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(descriptor!.Attributes["MaxAttempts"].Value, Is.EqualTo(3));
            Assert.That(descriptor.Attributes.ContainsKey("Injected"), Is.False);
        });
    }

    [Test]
    public void ACC08_CancelledToken_StopsResolving()
    {
        var resolver = InMemoryResourceAttributeResolver.Create("attempt").RequireValue();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Assert.That(resolver.ResolveAsync(new ResourceRef("attempt", "a-1"), cancellation.Token).IsCanceled, Is.True);
    }

    private static ResourceDescriptor Descriptor(string type, string id, string? status = null) =>
        new(type, id, Course, null, status, new Dictionary<string, AttributeValue>());
}

[TestFixture]
[Property("RequirementId", "ACC-08")]
public sealed class DevelopmentSeedGuardTests
{
    private IMembershipReader memberships = null!;
    private InMemoryResourceDescriptorResolver legacy = null!;
    private IReadOnlyList<InMemoryResourceAttributeResolver> resolvers = null!;

    [SetUp]
    public void SetUp()
    {
        var membershipReader = new InMemoryMembershipReader();
        legacy = new InMemoryResourceDescriptorResolver();
        Assert.That(AccessDevelopmentSeed.Populate(membershipReader, legacy).Error, Is.Null);

        memberships = membershipReader;
        resolvers = AccessDevelopmentSeed.CreateAttributeResolvers().RequireValue();
    }

    [Test]
    public void ACC08_SeedCoversExactlyTheResourceTypesOfTheCourseActions()
    {
        var seeded = resolvers.Select(resolver => resolver.ResourceType).ToArray();
        var expected = CourseRolePolicies.All
            .Select(definition => definition.Action.ResourceType!)
            .Distinct()
            .ToArray();

        Assert.That(seeded, Is.EquivalentTo(expected));
    }

    [Test]
    public async Task ACC08_LegacyPortsAndAttributeSources_AgreeOnCourseAndOwner()
    {
        foreach (var resource in AccessDevelopmentSeed.AllResources)
        {
            var descriptor = await Resolve(resource);

            Assert.That(descriptor, Is.Not.Null, $"{resource.Type}:{resource.Id} nema deskriptor");
            Assert.That(
                await legacy.ResolveCourseIdAsync(resource),
                Is.EqualTo(descriptor!.CourseId),
                $"kurs se razilazi za {resource.Type}:{resource.Id}");
            Assert.That(
                await legacy.ResolveOwnerIdAsync(resource),
                Is.EqualTo(descriptor.OwnerId),
                $"vlasnik se razilazi za {resource.Type}:{resource.Id}");
        }
    }

    [Test]
    public async Task ACC08_IncompleteAssignment_ExposesMissingAttributesNotDefaults()
    {
        var descriptor = await Resolve(AccessDevelopmentSeed.AssignmentIncompleteA);

        Assert.That(descriptor, Is.Not.Null);
        foreach (var key in new[]
                 {
                     ResourceAttributeKeys.Availability,
                     ResourceAttributeKeys.DueAtUtc,
                     ResourceAttributeKeys.MaxAttempts,
                     ResourceAttributeKeys.AttemptsUsed
                 })
        {
            Assert.That(descriptor!.Attributes[key].IsPresent, Is.False, key);
            Assert.That(descriptor.Attributes[key].Value, Is.Null, key);
        }
    }

    [Test]
    public async Task ACC08_CompleteAssignment_ExposesTypedAttributes()
    {
        var descriptor = await Resolve(AccessDevelopmentSeed.AssignmentA);

        Assert.That(descriptor, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(descriptor!.Attributes[ResourceAttributeKeys.MaxAttempts].Value, Is.EqualTo(3));
            Assert.That(descriptor.Attributes[ResourceAttributeKeys.AttemptsUsed].Value, Is.EqualTo(1));
            Assert.That(descriptor.Attributes[ResourceAttributeKeys.DueAtUtc].Value, Is.InstanceOf<DateTimeOffset>());
            Assert.That(
                descriptor.Attributes[ResourceAttributeKeys.Availability].Value,
                Is.EqualTo(ResourceAttributeKeys.AssignmentAvailabilities.Available));
        });
    }

    [Test]
    public async Task ACC08_ExpiredAssignment_HasPastDueDate()
    {
        var descriptor = await Resolve(AccessDevelopmentSeed.AssignmentExpiredA);

        Assert.That(descriptor, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(
                descriptor!.Attributes[ResourceAttributeKeys.Availability].Value,
                Is.EqualTo(ResourceAttributeKeys.AssignmentAvailabilities.Expired));
            Assert.That(
                (DateTimeOffset)descriptor.Attributes[ResourceAttributeKeys.DueAtUtc].Value!,
                Is.LessThan(new DateTimeOffset(2021, 1, 1, 0, 0, 0, TimeSpan.Zero)));
        });
    }

    [Test]
    public async Task ACC08_Guard_StudentReadsOwnAttempt_Permit() =>
        Assert.That(
            await Guard(AccessDevelopmentSeed.StudentA, "attempt.read", AccessDevelopmentSeed.AttemptA),
            Is.EqualTo(PolicyOutcome.Permit));

    [Test]
    public async Task ACC08_Guard_StudentReadsAttemptOfAnotherStudent_Deny() =>
        Assert.That(
            await Guard(AccessDevelopmentSeed.StudentA, "attempt.read", AccessDevelopmentSeed.AttemptB),
            Is.EqualTo(PolicyOutcome.Deny));

    [Test]
    public async Task ACC08_Guard_StudentReadsAttemptOfClassmateInSameCourse_Deny() =>
        Assert.That(
            await Guard(
                AccessDevelopmentSeed.StudentA,
                "attempt.read",
                AccessDevelopmentSeed.AttemptOfFormerStudentA),
            Is.EqualTo(PolicyOutcome.Deny));

    [Test]
    public async Task ACC08_Guard_StudentOfAnotherCourseReadsAttempt_Deny()
    {
        var otherCourseStudent = Guid.Parse("90000000-0000-0000-0000-000000000001");
        var membershipReader = new InMemoryMembershipReader();
        membershipReader.Set(new CourseMembership(
            otherCourseStudent,
            AccessDevelopmentSeed.CourseWeb2026,
            CourseRole.Student,
            MembershipStatus.Active,
            System.Collections.Frozen.FrozenSet<string>.Empty));

        var snapshot = EvaluationSnapshotBuilder.Default()
            .WithSubject(new SubjectRef(otherCourseStudent.ToString("D"), AccountState.Active))
            .WithMembership(await membershipReader.GetAsync(
                otherCourseStudent,
                AccessDevelopmentSeed.CourseWeb2026,
                CancellationToken.None))
            .WithResource(await Resolve(AccessDevelopmentSeed.AttemptA))
            .Build();

        Assert.That(
            new OwnershipScopeGuard().Evaluate(snapshot, "attempt.read").Outcome,
            Is.EqualTo(PolicyOutcome.Deny));
    }

    [TestCase(MembershipStatus.Left)]
    [TestCase(MembershipStatus.Suspended)]
    public async Task ACC08_MembershipWithInactiveStatus_Deny(MembershipStatus status)
    {
        var membershipReader = new InMemoryMembershipReader();
        membershipReader.Set(new CourseMembership(
            AccessDevelopmentSeed.StudentA,
            AccessDevelopmentSeed.CourseA,
            CourseRole.Student,
            status,
            System.Collections.Frozen.FrozenSet<string>.Empty));

        var snapshot = EvaluationSnapshotBuilder.Default()
            .WithSubject(new SubjectRef(
                AccessDevelopmentSeed.StudentA.ToString("D"),
                AccountState.Active))
            .WithMembership(await membershipReader.GetAsync(
                AccessDevelopmentSeed.StudentA,
                AccessDevelopmentSeed.CourseA,
                CancellationToken.None))
            .WithResource(await Resolve(AccessDevelopmentSeed.AttemptA))
            .Build();

        Assert.That(
            new OwnershipScopeGuard().Evaluate(snapshot, "attempt.read").Outcome,
            Is.EqualTo(PolicyOutcome.Deny));
    }

    [TestCase("lab.read")]
    [TestCase("attempt.read.course")]
    [TestCase("attempt.review")]
    public async Task ACC08_AssistantOnlyAllowedExplicitDelegatedActions(string action)
    {
        var membershipReader = new InMemoryMembershipReader();
        membershipReader.Set(new CourseMembership(
            AccessDevelopmentSeed.AssistantA,
            AccessDevelopmentSeed.CourseA,
            CourseRole.Assistant,
            MembershipStatus.Active,
            new HashSet<string>(StringComparer.Ordinal) { action }));

        var snapshot = EvaluationSnapshotBuilder.Default()
            .WithSubject(new SubjectRef(
                AccessDevelopmentSeed.AssistantA.ToString("D"),
                AccountState.Active))
            .WithMembership(await membershipReader.GetAsync(
                AccessDevelopmentSeed.AssistantA,
                AccessDevelopmentSeed.CourseA,
                CancellationToken.None))
            .WithResource(await Resolve(action.StartsWith("lab.", StringComparison.Ordinal)
                ? AccessDevelopmentSeed.LabA
                : AccessDevelopmentSeed.AttemptA))
            .Build();

        var definition = CourseRolePolicies.All
            .SingleOrDefault(value => value.Action.Id == action);

        Assert.That(snapshot.Resource, Is.Not.Null);
        Assert.That(definition, Is.Not.Null);
        Assert.That(
            new OwnershipScopeGuard().Evaluate(snapshot, action).Outcome,
            Is.EqualTo(PolicyOutcome.Permit));
    }

    [Test]
    public async Task ACC08_AssistantUndelegatedAction_Deny()
    {
        var membershipReader = new InMemoryMembershipReader();
        membershipReader.Set(new CourseMembership(
            AccessDevelopmentSeed.AssistantA,
            AccessDevelopmentSeed.CourseA,
            CourseRole.Assistant,
            MembershipStatus.Active,
            System.Collections.Frozen.FrozenSet<string>.Empty));

        var snapshot = EvaluationSnapshotBuilder.Default()
            .WithSubject(new SubjectRef(
                AccessDevelopmentSeed.AssistantA.ToString("D"),
                AccountState.Active))
            .WithMembership(await membershipReader.GetAsync(
                AccessDevelopmentSeed.AssistantA,
                AccessDevelopmentSeed.CourseA,
                CancellationToken.None))
            .WithResource(await Resolve(AccessDevelopmentSeed.AttemptA))
            .Build();

        Assert.That(
            new OwnershipScopeGuard().Evaluate(snapshot, "attempt.read.course").Outcome,
            Is.EqualTo(PolicyOutcome.Deny));
    }

    private async Task<ResourceDescriptor?> Resolve(ResourceRef resource)
    {
        var resolver = resolvers.SingleOrDefault(
            candidate => string.Equals(candidate.ResourceType, resource.Type, StringComparison.Ordinal));

        return resolver is null
            ? null
            : await resolver.ResolveAsync(resource, CancellationToken.None);
    }

    private async Task<PolicyOutcome> Guard(Guid accountId, string action, ResourceRef resource)
    {
        var descriptor = await Resolve(resource);
        CourseMembership? membership = null;

        if (descriptor?.CourseId is Guid courseId)
        {
            membership = await memberships.GetAsync(accountId, courseId, CancellationToken.None);
        }

        var snapshot = EvaluationSnapshotBuilder.Default()
            .WithSubject(new SubjectRef(accountId.ToString("D"), AccountState.Active))
            .WithMembership(membership)
            .WithResource(descriptor)
            .Build();

        return new OwnershipScopeGuard().Evaluate(snapshot, action).Outcome;
    }
}