using System.Data;
using System.Data.Common;
using Npgsql;
using Platform.Membership.Contracts;

namespace Platform.Api.Modules.Team21.Integration;

internal sealed class Team21CourseEnrollmentLock : ICourseEnrollmentLock
{
    public async ValueTask<CourseEnrollmentLockResult> LockForEnrollmentAsync(
        Guid courseId, DbTransaction transaction, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
            return await ValueTask.FromCanceled<CourseEnrollmentLockResult>(cancellationToken);

        if (transaction.Connection is not { } connection)
            return CourseEnrollmentLockResult.Unavailable;

        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT courses.lock_course_for_enrollment(@course_id)";
        var parameter = command.CreateParameter();
        parameter.ParameterName = "course_id";
        parameter.DbType = DbType.Guid;
        parameter.Value = courseId;
        command.Parameters.Add(parameter);

        try
        {
            return await command.ExecuteScalarAsync(cancellationToken) switch
            {
                "Active" => CourseEnrollmentLockResult.Open,
                "Archived" => CourseEnrollmentLockResult.Archived,
                null or DBNull => CourseEnrollmentLockResult.NotFound,
                _ => CourseEnrollmentLockResult.Unavailable
            };
        }
        catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.UndefinedFunction)
        {
            // A missing deployment function makes enrollment unavailable. Other SQL errors reach the store.
            return cancellationToken.IsCancellationRequested
                ? await ValueTask.FromCanceled<CourseEnrollmentLockResult>(cancellationToken)
                : CourseEnrollmentLockResult.Unavailable;
        }
    }
}
