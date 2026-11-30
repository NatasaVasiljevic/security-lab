using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Platform.Identity.Enums;
using Platform.Identity.Persistence;
using Platform.Membership.Application;
using Platform.Membership.Domain;
using Team21.Acc.Core.Courses;

namespace Platform.Api.Modules.Team21.Integration;

internal sealed class Team21CourseAuthorization(
    PlatformIdentityDbContext identity,
    IMembershipStore memberships,
    ILogger<Team21CourseAuthorization> logger) : ICourseAuthorization
{
    public async Task<bool> CanCreateAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
            return await Task.FromCanceled<bool>(cancellationToken);

        if (userId == Guid.Empty)
            return false;

        var allowed = false;
        try
        {
            allowed = await identity.Accounts.AnyAsync(
                account => account.Id == userId && account.Status == AccountStatus.Active
                    && account.Role == AccountRole.Administrator,
                cancellationToken);
        }
        catch (Exception error) when (IsSourceUnavailable(error))
        {
            logger.LogWarning("The ACC-01 Identity source is unavailable.");
        }

        return cancellationToken.IsCancellationRequested
            ? await Task.FromCanceled<bool>(cancellationToken)
            : allowed;
    }

    public async Task<bool> CanArchiveAsync(
        Guid userId, Guid courseId, CancellationToken cancellationToken = default) =>
        await FindActiveRoleAsync(userId, courseId, cancellationToken) is MemberRole.Teacher;

    public async Task<bool> CanViewAsync(
        Guid userId, Guid courseId, CancellationToken cancellationToken = default) =>
        await FindActiveRoleAsync(userId, courseId, cancellationToken)
            is MemberRole.Student or MemberRole.Assistant or MemberRole.Teacher;

    private async Task<MemberRole?> FindActiveRoleAsync(Guid userId, Guid courseId, CancellationToken ct)
    {
        if (ct.IsCancellationRequested)
            return await Task.FromCanceled<MemberRole?>(ct);

        if (userId == Guid.Empty || courseId == Guid.Empty)
            return null;

        CourseMember? membership = null;
        try
        {
            membership = await memberships.FindActiveAsync(courseId, userId, ct);
        }
        catch (Exception error) when (IsSourceUnavailable(error))
        {
            logger.LogWarning("The ACC-01 Membership source is unavailable.");
        }

        if (ct.IsCancellationRequested)
            return await Task.FromCanceled<MemberRole?>(ct);

        return membership is { Status: MemberStatus.Active }
            && membership.AccountId == userId && membership.CourseId == courseId
            ? membership.Role
            : null;
    }

    private static bool IsSourceUnavailable(Exception error) =>
        error is DbException or TimeoutException
            or InvalidOperationException { InnerException: DbException or TimeoutException };
}
