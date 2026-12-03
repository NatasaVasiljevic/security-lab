using System.Data.Common;
using System.Net.Sockets;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Platform.Identity.Enums;
using Platform.Identity.Persistence;
using Platform.Membership.Application;
using Platform.Membership.Contracts;
using Platform.Membership.Domain;
using Team21.Acc.Core.Common;
using Team21.Acc.Core.Courses;

namespace Platform.Api.Modules.Team21.Integration;

internal sealed class Team21CourseAuthorization(
    PlatformIdentityDbContext identity,
    IMembershipStore memberships,
    ILogger<Team21CourseAuthorization> logger) : ICourseAuthorization
{
    public async Task<Result<bool>> CanCreateAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
            return await Task.FromCanceled<Result<bool>>(cancellationToken);

        if (userId == Guid.Empty)
            return false;

        bool allowed;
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
            return await SourceUnavailableAsync(cancellationToken);
        }

        return cancellationToken.IsCancellationRequested
            ? await Task.FromCanceled<Result<bool>>(cancellationToken)
            : Result<bool>.Success(allowed);
    }

    public Task<Result<bool>> CanArchiveAsync(
        Guid userId, Guid courseId, CancellationToken cancellationToken = default) =>
        CheckMembershipAsync(userId, courseId, static role => role == MemberRole.Teacher, cancellationToken);

    public Task<Result<bool>> CanViewAsync(
        Guid userId, Guid courseId, CancellationToken cancellationToken = default) =>
        CheckMembershipAsync(userId, courseId,
            static role => role is MemberRole.Student or MemberRole.Assistant or MemberRole.Teacher, cancellationToken);

    private async Task<Result<bool>> CheckMembershipAsync(
        Guid userId, Guid courseId, Func<MemberRole, bool> allows, CancellationToken ct)
    {
        if (ct.IsCancellationRequested)
            return await Task.FromCanceled<Result<bool>>(ct);

        if (userId == Guid.Empty || courseId == Guid.Empty)
            return false;

        ReadResult<CourseMember> result;
        try
        {
            result = await memberships.FindActiveAsync(courseId, userId, ct);
        }
        catch (Exception error) when (IsSourceUnavailable(error))
        {
            logger.LogWarning("The ACC-01 Membership source is unavailable.");
            return await SourceUnavailableAsync(ct);
        }

        if (ct.IsCancellationRequested)
            return await Task.FromCanceled<Result<bool>>(ct);

        if (result.Status == ReadStatus.Unavailable)
            return await SourceUnavailableAsync(ct);
        if (result.Status == ReadStatus.Failed)
            return Error.Internal("Course authorization could not be completed.");

        return result.IsFound && result.Value is { Status: MemberStatus.Active } membership
            && membership.AccountId == userId && membership.CourseId == courseId
            && allows(membership.Role);
    }

    private static Task<Result<bool>> SourceUnavailableAsync(CancellationToken ct) =>
        ct.IsCancellationRequested
            ? Task.FromCanceled<Result<bool>>(ct)
            : Task.FromResult(Result<bool>.Failure(Error.Unavailable("Course authorization is temporarily unavailable.")));

    private static bool IsSourceUnavailable(Exception error) => error switch
    {
        TimeoutException => true,
        PostgresException postgres => postgres.IsTransient || postgres.SqlState is
            PostgresErrorCodes.InsufficientPrivilege or PostgresErrorCodes.InvalidCatalogName or
            PostgresErrorCodes.InvalidSchemaName,
        NpgsqlException { InnerException: IOException or SocketException } => true,
        DbException { IsTransient: true } => true,
        InvalidOperationException { InnerException: DbException or TimeoutException } wrapper =>
            IsSourceUnavailable(wrapper.InnerException!),
        _ => false
    };
}
