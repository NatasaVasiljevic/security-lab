using System.Collections.Frozen;
using Platform.Access.Contracts;
using Platform.Membership.Application;
using Platform.Membership.Contracts;
using Platform.Membership.Domain;
using Platform.Membership.Infrastructure.Persistence;
using Team21.Acc.Core.Groups.Visibility;
using Team21.Acc.Core.Groups.Visibility.Interfaces;
using AccessCourseRole = Platform.Access.Domain.Enums.CourseRole;
using AccessMembership = Platform.Access.Domain.Models.CourseMembership;
using MembershipStatus = Platform.Access.Domain.Enums.MembershipStatus;

namespace Platform.Api.Modules.Team21.Integration;

internal sealed class Team21CourseMembershipReader : ICourseMembershipReader
{
    private readonly Func<Guid, Guid, CancellationToken, ValueTask<AccessMembership?>> _read;
    private readonly ILogger<Team21CourseMembershipReader> _logger;

    public Team21CourseMembershipReader(
        IMembershipReader source, ILogger<Team21CourseMembershipReader> logger)
        : this(source.GetAsync, logger)
    {
    }

    private Team21CourseMembershipReader(
        Func<Guid, Guid, CancellationToken, ValueTask<AccessMembership?>> read,
        ILogger<Team21CourseMembershipReader> logger)
    {
        _read = read;
        _logger = logger;
    }

    public static Team21CourseMembershipReader ForDevelopment(
        IMembershipStore store, ILogger<Team21CourseMembershipReader> logger) =>
        new((accountId, courseId, ct) => ReadDevelopmentMembershipAsync(store, logger, accountId, courseId, ct), logger);

    public async Task<CourseMembership?> FindAsync(Guid accountId, Guid courseId, CancellationToken ct = default)
    {
        if (ct.IsCancellationRequested)
            return await Task.FromCanceled<CourseMembership?>(ct);

        if (accountId == Guid.Empty || courseId == Guid.Empty)
            return null;

        AccessMembership? membership;
        try
        {
            membership = await _read(accountId, courseId, ct);
        }
        catch (Exception error) when (ct.IsCancellationRequested && DatabaseFailures.IsDatabaseError(error))
        {
            return await Task.FromCanceled<CourseMembership?>(ct);
        }

        if (ct.IsCancellationRequested)
            return await Task.FromCanceled<CourseMembership?>(ct);

        if (membership is not { Status: MembershipStatus.Active }
            || membership.AccountId != accountId
            || membership.CourseId != courseId)
            return null;

        CourseRole? role = membership.Role switch
        {
            AccessCourseRole.Student => CourseRole.Student,
            AccessCourseRole.Assistant => CourseRole.Assistant,
            AccessCourseRole.Teacher => CourseRole.Teacher,
            _ => null
        };

        // ACC-07 does not delegate access to Team 21 materials.
        return role is { } mapped
            ? new CourseMembership(courseId, mapped, Active: true, CanReview: false)
            : null;
    }

    private static async ValueTask<AccessMembership?> ReadDevelopmentMembershipAsync(
        IMembershipStore store, ILogger<Team21CourseMembershipReader> logger,
        Guid accountId, Guid courseId, CancellationToken ct)
    {
        var result = await store.FindActiveAsync(courseId, accountId, ct);
        if (!ct.IsCancellationRequested && result.Status is ReadStatus.Unavailable or ReadStatus.Failed)
            logger.Log(result.Status == ReadStatus.Failed ? LogLevel.Error : LogLevel.Warning,
                "The Team 21 course membership source returned {Status}.", result.Status);

        // The legacy ACC-06 contract remains nullable until the separate lookup integration.
        if (!result.IsFound || result.Value is not { Status: MemberStatus.Active } member)
            return null;

        var role = member.Role switch
        {
            MemberRole.Student => AccessCourseRole.Student,
            MemberRole.Assistant => AccessCourseRole.Assistant,
            MemberRole.Teacher => AccessCourseRole.Teacher,
            _ => AccessCourseRole.Unknown
        };

        return new AccessMembership(member.AccountId, member.CourseId, role, MembershipStatus.Active,
            FrozenSet<string>.Empty);
    }
}
