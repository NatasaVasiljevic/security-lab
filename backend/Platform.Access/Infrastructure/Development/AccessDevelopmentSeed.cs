using System.Collections.Frozen;
using Platform.Access.Contracts;
using Platform.Access.Domain.Constants;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Access.Infrastructure.Membership;
using Platform.Access.Infrastructure.Resources;

namespace Platform.Access.Infrastructure.Development;


public static class AccessDevelopmentSeed
{
    public static readonly Guid CourseOib2026 = Guid.Parse("21000000-0000-0000-0000-000000000001");
    public static readonly Guid CourseWeb2026 = Guid.Parse("21000000-0000-0000-0000-000000000002");
    public static readonly Guid CourseOib2025 = Guid.Parse("21000000-0000-0000-0000-000000000003");
    public static readonly Guid CourseA = CourseOib2026;
    public static readonly Guid CourseB = CourseWeb2026;

    public static readonly Guid Administrator = Guid.Parse("11111111-1111-1111-1111-111111111111");
    public static readonly Guid StudentA = Guid.Parse("22222222-2222-2222-2222-222222222222");
    public static readonly Guid StudentB = Guid.Parse("33333333-3333-3333-3333-333333333333");
    public static readonly Guid TeacherA = Guid.Parse("44444444-4444-4444-4444-444444444444");
    public static readonly Guid BlockedStudentA = Guid.Parse("55555555-5555-5555-5555-555555555555");
    public static readonly Guid TeacherB = Guid.Parse("66666666-6666-6666-6666-666666666666");
    public static readonly Guid AssistantA = Guid.Parse("77777777-7777-7777-7777-777777777777");
    public static readonly Guid FormerStudentA = Guid.Parse("88888888-8888-8888-8888-888888888888");

    public static readonly ResourceRef LabA = new("laboratory", "30000000-0000-0000-0000-000000000001");
    public static readonly ResourceRef LabArchivedA = new("laboratory", "30000000-0000-0000-0000-000000000002");
    public static readonly ResourceRef LabB = new("laboratory", "30000000-0000-0000-0000-000000000003");

    public static readonly ResourceRef AssignmentA = new("assignment", "10000000-0000-0000-0000-0000000000a1");
    public static readonly ResourceRef AssignmentExpiredA = new("assignment", "10000000-0000-0000-0000-0000000000a2");
    public static readonly ResourceRef AssignmentIncompleteA = new("assignment", "10000000-0000-0000-0000-0000000000a3");
    public static readonly ResourceRef AssignmentB = new("assignment", "10000000-0000-0000-0000-0000000000b1");
    public static readonly ResourceRef AssignmentArchivedCourse = new("assignment", "10000000-0000-0000-0000-0000000000c1");
    public static readonly ResourceRef AssignmentExtendedA = new("assignment", "10000000-0000-0000-0000-0000000000e1");
    public static readonly ResourceRef AssignmentLateStartA = new("assignment", "10000000-0000-0000-0000-0000000000e2");
    public static readonly ResourceRef AssignmentAtLimitA = new("assignment", "10000000-0000-0000-0000-0000000000e3");
    public static readonly ResourceRef AssignmentArchivedA = new("assignment", "10000000-0000-0000-0000-0000000000e4");
    public static readonly ResourceRef AssignmentArchivedLabA = new("assignment", "10000000-0000-0000-0000-0000000000e5");
    public static readonly ResourceRef AssignmentMissingAttemptCountA = new("assignment", "10000000-0000-0000-0000-0000000000e6");

    public static readonly ResourceRef AttemptA = new("attempt", "20000000-0000-0000-0000-0000000000a1");
    public static readonly ResourceRef AttemptSubmittedA = new("attempt", "20000000-0000-0000-0000-0000000000a2");
    public static readonly ResourceRef AttemptAwaitingReviewA = new("attempt", "20000000-0000-0000-0000-0000000000a3");
    public static readonly ResourceRef AttemptB = new("attempt", "20000000-0000-0000-0000-0000000000b1");
    public static readonly ResourceRef AttemptOfFormerStudentA = new("attempt", "20000000-0000-0000-0000-0000000000c1");
    public static readonly ResourceRef HistoricalAttemptOib2025 = new("attempt", "20000000-0000-0000-0000-0000000000d1");

    private static readonly DateTimeOffset FutureDue = new(2099, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset PastDue = new(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public static IReadOnlyList<ResourceRef> AllResources =>
        CreateDescriptors().Select(descriptor => new ResourceRef(descriptor.Type, descriptor.Id)).ToList();

    public static AccessResult Populate(InMemoryMembershipReader memberships, InMemoryResourceDescriptorResolver resources)
    {
        if (memberships is null || resources is null)
        {
            return AccessResult.Failure(AccessErrorCode.InvalidInput, "Development seed requires both stores.");
        }

        var descriptors = CreateDescriptors();
        if (descriptors.Any(descriptor => descriptor.CourseId is null || descriptor.CourseId == Guid.Empty ||
            descriptor.OwnerId == Guid.Empty))
        {
            return AccessResult.Failure(AccessErrorCode.InvalidConfiguration,
                "A development resource is missing a valid course or owner.");
        }

        var members = new[]
        {
            Member(TeacherA, CourseA, CourseRole.Teacher),
            Member(StudentA, CourseA, CourseRole.Student),
            Member(StudentB, CourseA, CourseRole.Student),
            Member(BlockedStudentA, CourseA, CourseRole.Student),
            Member(FormerStudentA, CourseA, CourseRole.Student, MembershipStatus.Left),
            new CourseMembership(AssistantA, CourseA, CourseRole.Assistant, MembershipStatus.Active,
                new HashSet<string>(StringComparer.Ordinal)
                {
                    AccessActions.LabRead.Id,
                    AccessActions.AttemptReadCourse.Id,
                    AccessActions.AttemptReview.Id
                }),
            Member(StudentB, CourseB, CourseRole.Student),
            Member(TeacherB, CourseB, CourseRole.Teacher),
            Member(TeacherA, CourseOib2025, CourseRole.Teacher),
            Member(StudentA, CourseOib2025, CourseRole.Student)
        };
        foreach (var member in members)
        {
            var result = memberships.Set(member);
            if (result.Error is not null)
            {
                return result;
            }
        }

        foreach (var descriptor in descriptors)
        {
            var resource = new ResourceRef(descriptor.Type, descriptor.Id);
            var course = resources.SetCourse(resource, descriptor.CourseId.GetValueOrDefault());
            if (course.Error is not null)
            {
                return course;
            }

            if (descriptor.OwnerId is { } ownerId)
            {
                var owner = resources.SetOwner(resource, ownerId);
                if (owner.Error is not null)
                {
                    return owner;
                }
            }
        }

        return AccessResult.Success;
    }

    public static AccessResult<IReadOnlyList<InMemoryResourceAttributeResolver>> CreateAttributeResolvers()
    {
        var resolvers = new List<InMemoryResourceAttributeResolver>();
        foreach (var group in CreateDescriptors().GroupBy(descriptor => descriptor.Type, StringComparer.Ordinal))
        {
            var created = InMemoryResourceAttributeResolver.Create(group.Key);
            if (created.Error is { } error)
            {
                return AccessResult<IReadOnlyList<InMemoryResourceAttributeResolver>>.Failure(error);
            }

            var resolver = created.Value!;
            foreach (var descriptor in group)
            {
                if (resolver.Set(descriptor).Error is { } setError)
                {
                    return AccessResult<IReadOnlyList<InMemoryResourceAttributeResolver>>.Failure(setError);
                }
            }

            resolvers.Add(resolver);
        }

        return AccessResult<IReadOnlyList<InMemoryResourceAttributeResolver>>.Success(resolvers.AsReadOnly());
    }

    public static IReadOnlyList<ResourceDescriptor> CreateDescriptors() =>
    [
        Descriptor(LabA, CourseA, null, ResourceAttributeKeys.LaboratoryStatuses.Draft,
            Text(ResourceAttributeKeys.CourseStatus, ResourceAttributeKeys.CourseStatuses.Active),
            (ResourceAttributeKeys.LaboratoryPublished, AttributeValue.Of(true))),
        Descriptor(LabArchivedA, CourseA, null, ResourceAttributeKeys.LaboratoryStatuses.Archived,
            Text(ResourceAttributeKeys.CourseStatus, ResourceAttributeKeys.CourseStatuses.Active),
            (ResourceAttributeKeys.LaboratoryPublished, AttributeValue.Of(false))),
        Descriptor(LabB, CourseB, null, ResourceAttributeKeys.LaboratoryStatuses.Draft,
            Text(ResourceAttributeKeys.CourseStatus, ResourceAttributeKeys.CourseStatuses.Active)),

        AssignmentDescriptor(AssignmentA, CourseA, StudentA,
            ResourceAttributeKeys.AssignmentAvailabilities.Available, FutureDue, maxAttempts: 3, attemptsUsed: 1),
        AssignmentDescriptor(AssignmentExpiredA, CourseA, StudentA,
            ResourceAttributeKeys.AssignmentAvailabilities.Expired, PastDue, maxAttempts: 3, attemptsUsed: 1),
        AssignmentDescriptor(AssignmentB, CourseB, StudentB,
            ResourceAttributeKeys.AssignmentAvailabilities.Available, FutureDue, maxAttempts: 3, attemptsUsed: 0),
        AssignmentDescriptor(AssignmentArchivedCourse, CourseOib2025, StudentA,
            ResourceAttributeKeys.AssignmentAvailabilities.Available, FutureDue, maxAttempts: 3, attemptsUsed: 0,
            courseStatus: ResourceAttributeKeys.CourseStatuses.Archived),
        AssignmentDescriptor(AssignmentExtendedA, CourseA, StudentA,
            ResourceAttributeKeys.AssignmentAvailabilities.Available, PastDue, maxAttempts: 3, attemptsUsed: 1),
        AssignmentDescriptor(AssignmentLateStartA, CourseA, StudentA,
            ResourceAttributeKeys.AssignmentAvailabilities.Available, PastDue, maxAttempts: 3, attemptsUsed: 1,
            allowStartAfterDeadline: true),
        AssignmentDescriptor(AssignmentAtLimitA, CourseA, StudentA,
            ResourceAttributeKeys.AssignmentAvailabilities.Available, FutureDue, maxAttempts: 3, attemptsUsed: 3),
        AssignmentDescriptor(AssignmentArchivedA, CourseA, StudentA,
            ResourceAttributeKeys.AssignmentAvailabilities.Archived, FutureDue, maxAttempts: 3, attemptsUsed: 1,
            assignmentStatus: ResourceAttributeKeys.AssignmentStatuses.Archived),
        AssignmentDescriptor(AssignmentArchivedLabA, CourseA, StudentA,
            ResourceAttributeKeys.AssignmentAvailabilities.Available, FutureDue, maxAttempts: 3, attemptsUsed: 1,
            laboratoryStatus: ResourceAttributeKeys.LaboratoryStatuses.Archived),
        AssignmentDescriptor(AssignmentMissingAttemptCountA, CourseA, StudentA,
            ResourceAttributeKeys.AssignmentAvailabilities.Available, FutureDue, maxAttempts: 3, attemptsUsed: null),

        Descriptor(AssignmentIncompleteA, CourseA, StudentA, ResourceAttributeKeys.AssignmentStatuses.Active,
            Text(ResourceAttributeKeys.CourseStatus, ResourceAttributeKeys.CourseStatuses.Active),
            Text(ResourceAttributeKeys.LaboratoryStatus, ResourceAttributeKeys.LaboratoryStatuses.Draft),
            Missing(ResourceAttributeKeys.Availability),
            Missing(ResourceAttributeKeys.DueAtUtc),
            Missing(ResourceAttributeKeys.MaxAttempts),
            Missing(ResourceAttributeKeys.AttemptsUsed)),

        AttemptDescriptor(AttemptA, CourseA, StudentA, ResourceAttributeKeys.AttemptStatuses.InProgress),
        AttemptDescriptor(AttemptSubmittedA, CourseA, StudentA, ResourceAttributeKeys.AttemptStatuses.Submitted),
        AttemptDescriptor(
            AttemptAwaitingReviewA,
            CourseA,
            StudentA,
            ResourceAttributeKeys.AttemptStatuses.AwaitingManualReview),
        AttemptDescriptor(AttemptB, CourseB, StudentB, ResourceAttributeKeys.AttemptStatuses.InProgress),
        AttemptDescriptor(AttemptOfFormerStudentA, CourseA, FormerStudentA,
            ResourceAttributeKeys.AttemptStatuses.InProgress),
        AttemptDescriptor(HistoricalAttemptOib2025, CourseOib2025, StudentA,
            ResourceAttributeKeys.AttemptStatuses.Completed, ResourceAttributeKeys.CourseStatuses.Archived)
    ];

    internal static DateTimeOffset? GetIndividualDueAt(ResourceDescriptor assignment) =>
        assignment.Id == AssignmentExtendedA.Id && assignment.OwnerId == StudentA ? FutureDue : null;

    private static ResourceDescriptor AssignmentDescriptor(
        ResourceRef resource,
        Guid courseId,
        Guid ownerId,
        string availability,
        DateTimeOffset dueAtUtc,
        int maxAttempts,
        int? attemptsUsed,
        string courseStatus = ResourceAttributeKeys.CourseStatuses.Active,
        bool allowStartAfterDeadline = false,
        string assignmentStatus = ResourceAttributeKeys.AssignmentStatuses.Active,
        string laboratoryStatus = ResourceAttributeKeys.LaboratoryStatuses.Draft) =>
        Descriptor(resource, courseId, ownerId, assignmentStatus,
            Text(ResourceAttributeKeys.CourseStatus, courseStatus),
            Text(ResourceAttributeKeys.LaboratoryStatus, laboratoryStatus),
            Text(ResourceAttributeKeys.Availability, availability),
            (ResourceAttributeKeys.DueAtUtc, AttributeValue.Of(dueAtUtc)),
            (ResourceAttributeKeys.AllowStartAfterDeadline, AttributeValue.Of(allowStartAfterDeadline)),
            (ResourceAttributeKeys.MaxAttempts, AttributeValue.Of(maxAttempts)),
            (ResourceAttributeKeys.AttemptsUsed, attemptsUsed is { } used
                ? AttributeValue.Of(used)
                : AttributeValue.Missing));

    private static ResourceDescriptor AttemptDescriptor(
        ResourceRef resource,
        Guid courseId,
        Guid ownerId,
        string status,
        string courseStatus = ResourceAttributeKeys.CourseStatuses.Active) =>
        Descriptor(resource, courseId, ownerId, status,
            Text(ResourceAttributeKeys.CourseStatus, courseStatus));

    private static ResourceDescriptor Descriptor(
        ResourceRef resource,
        Guid courseId,
        Guid? ownerId,
        string status,
        params (string Key, AttributeValue Value)[] attributes) =>
        new(
            resource.Type,
            resource.Id,
            courseId,
            ownerId,
            status,
            attributes.ToDictionary(item => item.Key, item => item.Value, StringComparer.Ordinal));

    private static (string Key, AttributeValue Value) Text(string key, string value) =>
        (key, AttributeValue.Of(value));

    private static (string Key, AttributeValue Value) Missing(string key) =>
        (key, AttributeValue.Missing);

    private static CourseMembership Member(
        Guid accountId,
        Guid courseId,
        CourseRole role,
        MembershipStatus status = MembershipStatus.Active) =>
        new(accountId, courseId, role, status, FrozenSet<string>.Empty);
}
