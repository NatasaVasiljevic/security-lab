using Team21.Acc.Core.Common;
using Team21.Acc.Core.Courses;

namespace Team21.Acc.Infrastructure.Courses.Authorization;

/// <summary>
/// Used outside Development until real roles exist. Nobody may create, archive or read.
/// </summary>
public sealed class DenyAllCourseAuthorization : ICourseAuthorization
{
    public Task<Result<bool>> CanCreateAsync(
        Guid userId,
        CancellationToken cancellationToken = default) => DenyAsync(cancellationToken);

    public Task<Result<bool>> CanArchiveAsync(
        Guid userId,
        Guid courseId,
        CancellationToken cancellationToken = default) => DenyAsync(cancellationToken);

    public Task<Result<bool>> CanViewAsync(
        Guid userId,
        Guid courseId,
        CancellationToken cancellationToken = default) => DenyAsync(cancellationToken);

    private static Task<Result<bool>> DenyAsync(CancellationToken ct) =>
        ct.IsCancellationRequested ? Task.FromCanceled<Result<bool>>(ct) : Task.FromResult<Result<bool>>(false);
}
