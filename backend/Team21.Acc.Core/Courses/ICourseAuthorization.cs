using Team21.Acc.Core.Common;

namespace Team21.Acc.Core.Courses;

/// <summary>
/// Who may create, archive and read courses.
/// </summary>
public interface ICourseAuthorization
{
    Task<Result<bool>> CanCreateAsync(
        Guid userId,
        CancellationToken cancellationToken = default);

    Task<Result<bool>> CanArchiveAsync(
        Guid userId,
        Guid courseId,
        CancellationToken cancellationToken = default);

    Task<Result<bool>> CanViewAsync(
        Guid userId,
        Guid courseId,
        CancellationToken cancellationToken = default);
}
