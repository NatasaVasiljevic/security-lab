using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using Team21.Acc.Core.Common;
using Team21.Acc.Core.Courses;
using Team21.Acc.Core.Interfaces;
using Team21.Acc.Infrastructure.Courses.Data;

namespace Team21.Acc.Infrastructure.Courses.Services;

/// <summary>
/// Creating and archiving courses (ACC-01). Archiving is a status change, nothing is deleted.
/// </summary>
public sealed class CourseService : ICourseService
{
    private readonly ICoursesDbContext _context;
    private readonly ICurrentActor _actor;
    private readonly ICourseAuthorization _authorization;
    private readonly IAuditTrail _audit;
    private readonly ICourseAudit? _courseAudit;

    public CourseService(
        ICoursesDbContext context,
        ICurrentActor actor,
        ICourseAuthorization authorization,
        IAuditTrail audit,
        ICourseAudit? courseAudit = null)
    {
        _context = context;
        _actor = actor;
        _authorization = authorization;
        _audit = audit;
        _courseAudit = courseAudit;
    }

    public async Task<Result<CourseDto>> CreateAsync(
        CreateCourseRequest request,
        CancellationToken cancellationToken = default)
    {
        if (!_actor.IsAuthenticated ||
            _actor.UserId is not Guid userId ||
            userId == Guid.Empty)
        {
            return Error.Unauthorized("Sign in first.");
        }

        if (!await _authorization.CanCreateAsync(userId, cancellationToken))
        {
            if (_courseAudit is null)
                await _audit.RecordAsync("course.create", Guid.Empty, AuditOutcome.Denied, cancellationToken);
            else
                await _courseAudit.RecordCreationDeniedAsync();
            return Error.Forbidden("Not allowed to create courses.");
        }

        if (string.IsNullOrWhiteSpace(request.Code))
            return Error.Validation("Course code is required.");

        if (string.IsNullOrWhiteSpace(request.Name))
            return Error.Validation("Course name is required.");

        var code = request.Code.Trim().ToUpperInvariant();
        var name = request.Name.Trim();
        var description = request.Description?.Trim() ?? string.Empty;

        if (code.Length > Course.MaxCodeLength)
            return Error.Validation("Course code is too long.");

        if (name.Length > Course.MaxNameLength)
            return Error.Validation("Course name is too long.");

        if (description.Length > Course.MaxDescriptionLength)
            return Error.Validation("Course description is too long.");

        // The unique index below still catches two creates racing each other
        var exists = await _context.Courses
            .AnyAsync(course => course.Code == code, cancellationToken);

        if (exists)
            return Error.Conflict("Course code already exists.");

        var course = new Course(code, name, description, userId);

        _context.Courses.Add(course);

        try
        {
            var saved = await SaveChangeAsync(course, userId, CourseAuditChange.Created, cancellationToken);
            if (saved.Error is { } error)
                return error;
        }
        catch (DbUpdateException ex) when (
            ex.InnerException is PostgresException
            {
                SqlState: PostgresErrorCodes.UniqueViolation,
                ConstraintName: "IX_Courses_Code"
            })
        {
            return Error.Conflict("Course code already exists.");
        }

        return ToDto(course);
    }

    public async Task<Result> ArchiveAsync(
        Guid courseId,
        CancellationToken cancellationToken = default)
    {
        if (!_actor.IsAuthenticated ||
            _actor.UserId is not Guid userId ||
            userId == Guid.Empty)
        {
            return Error.Unauthorized("Sign in first.");
        }

        // Same answer as a missing course, a denial must not show the course exists
        if (!await _authorization.CanArchiveAsync(
                userId, courseId, cancellationToken))
        {
            await _audit.RecordAsync("course.archive", courseId, AuditOutcome.Denied, cancellationToken);
            return Error.NotFound("Course not found.");
        }

        var course = await _context.Courses
            .SingleOrDefaultAsync(
                course => course.Id == courseId,
                cancellationToken);

        if (course is null)
            return Error.NotFound("Course not found.");

        if (course.Status == CourseStatus.Archived)
            return Result.Success();

        course.Archive(userId);

        try
        {
            return await SaveChangeAsync(course, userId, CourseAuditChange.Archived, cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Error.Conflict(
                "Course was modified concurrently. Please retry.");
        }
    }

    private async Task<Result> SaveChangeAsync(Course course, Guid actorId, CourseAuditChange change, CancellationToken ct)
    {
        var committed = false;
        try
        {
            if (ct.IsCancellationRequested)
                return await Task.FromCanceled<Result>(ct);

            if (_courseAudit is null)
                return Error.Unavailable("Course change could not be recorded.");

            await using var transaction = await _context.BeginTransactionAsync(ct);
            await _context.SaveChangesAsync(ct);
            if (!await _courseAudit.RecordChangeAsync(change, course.Id, actorId, transaction.GetDbTransaction(), ct))
                return Error.Unavailable("Course change could not be recorded.");

            try
            {
                await transaction.CommitAsync(ct);
            }
            catch (Exception ex) when (ex is DbException or TimeoutException or InvalidOperationException)
            {
                if (ct.IsCancellationRequested)
                    return await Task.FromCanceled<Result>(ct);

                return Error.Unavailable("Course change commit could not be confirmed.");
            }

            committed = true;
            return Result.Success();
        }
        finally
        {
            if (!committed)
                _context.ClearChangeTracker();
        }
    }

    public async Task<Result<CourseDto>> GetCourseAsync(
        Guid courseId,
        CancellationToken cancellationToken = default)
    {
        if (!_actor.IsAuthenticated ||
            _actor.UserId is not Guid userId ||
            userId == Guid.Empty)
        {
            return Error.Unauthorized("Sign in first.");
        }

        // Same answer as a missing course, a denial must not show the course exists
        if (!await _authorization.CanViewAsync(
                userId, courseId, cancellationToken))
        {
            return Error.NotFound("Course not found.");
        }

        var course = await _context.Courses
            .AsNoTracking()
            .SingleOrDefaultAsync(
                course => course.Id == courseId,
                cancellationToken);

        if (course is null)
            return Error.NotFound("Course not found.");

        return ToDto(course);
    }

    public async Task<Result<IReadOnlyList<CourseDto>>> GetCoursesAsync(
        CancellationToken cancellationToken = default)
    {
        if (!_actor.IsAuthenticated ||
            _actor.UserId is not Guid userId ||
            userId == Guid.Empty)
        {
            return Error.Unauthorized("Sign in first.");
        }

        // Archived courses stay in the list, ACC-01 keeps their history readable
        var courses = await _context.Courses
            .AsNoTracking()
            .OrderBy(course => course.Code)
            .ToListAsync(cancellationToken);

        // Apply the same course authorization to the list and to individual reads.
        var visible = new List<CourseDto>(courses.Count);

        foreach (var course in courses)
        {
            if (await _authorization.CanViewAsync(
                    userId, course.Id, cancellationToken))
            {
                visible.Add(ToDto(course));
            }
        }

        return Result<IReadOnlyList<CourseDto>>.Success(visible);
    }

    private static CourseDto ToDto(Course course) =>
        new(
            course.Id,
            course.Code,
            course.Name,
            course.Description,
            course.Status.ToString(),
            course.CreatedAt,
            course.ArchivedAt);
}
