using Microsoft.Extensions.Logging.Abstractions;
using Platform.Api.Modules.Laboratories.Application;
using Platform.LabMetadata;
using Platform.LaboratoryPersistence.Application;
using Platform.LabVisibility.Contracts;
using Platform.LabVisibility.Infrastructure.Membership;

namespace Laboratories.Tests;

internal static class LabSearchTestContext
{
    public static readonly Guid CourseId = Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc");

    public static (LaboratorySearchService Search, LaboratorySearchOptionsService Options) CreateServices(
        ILaboratoryListing repository, ICourseMembership membership, IAccessDecision access,
        ILabPublicContentReader publicContent, ILaboratoryMetadataReader? metadata = null)
    {
        var searchAccess = new LaboratorySearchAccess(repository, access, new LaboratoryReadAccess(membership, publicContent));
        return (new(searchAccess, NullLogger<LaboratorySearchService>.Instance, metadata), new(searchAccess, metadata));
    }

    public static LabSearchFilters Filters(
        LaboratoryDifficulty? difficulty = null, LaboratoryType? type = null, IReadOnlyList<string>? tags = null) =>
        LabSearchFilters.Bind([
            ("difficulty", difficulty is { } d ? [d.ToString()] : []),
            ("type", type is { } t ? [t.ToString()] : []),
            ("tag", tags ?? []),
        ]);

    public static InMemoryCourseMembership CreateMembership()
    {
        var membership = new InMemoryCourseMembership();
        foreach (string id in new[] { "marko", "jelena" })
        {
            membership.Set(CourseId, CallerId.From(new Caller(id))!.Value, CourseRole.Teacher);
        }

        membership.Set(CourseId, CallerId.From(new Caller("ana"))!.Value, CourseRole.Student);
        return membership;
    }

    private sealed record Caller(string UserId) : IIdentityContext
    {
        public bool IsAuthenticated => true;
        public PlatformRole? Role => PlatformRole.Teacher;
    }
}
