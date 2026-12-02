using System.Data.Common;
using System.Net.Sockets;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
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
    private readonly ILogger<CourseService>? _logger;
    private bool _contextUnavailable;

    public CourseService(
        ICoursesDbContext context,
        ICurrentActor actor,
        ICourseAuthorization authorization,
        IAuditTrail audit,
        ICourseAudit? courseAudit = null,
        ILogger<CourseService>? logger = null)
    {
        _context = context;
        _actor = actor;
        _authorization = authorization;
        _audit = audit;
        _courseAudit = courseAudit;
        _logger = logger;
    }

    public Task<Result<CourseDto>> CreateAsync(
        CreateCourseRequest request,
        CancellationToken cancellationToken = default) =>
        ExecuteAsync(() => CreateCoreAsync(request, cancellationToken), Result<CourseDto>.Failure, cancellationToken);

    private async Task<Result<CourseDto>> CreateCoreAsync(
        CreateCourseRequest request,
        CancellationToken cancellationToken = default)
    {
        if (!_actor.IsAuthenticated ||
            _actor.UserId is not Guid userId ||
            userId == Guid.Empty)
        {
            return Error.Unauthorized("Sign in first.");
        }

        var authorization = await _authorization.CanCreateAsync(userId, cancellationToken);
        if (authorization.IsFailure)
            return authorization.Error!;

        if (!authorization.Value)
        {
            await RecordDenialAsync("course.create", _courseAudit is null
                ? () => _audit.RecordAsync("course.create", Guid.Empty, AuditOutcome.Denied, cancellationToken)
                : _courseAudit.RecordCreationDeniedAsync, cancellationToken);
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

        var saved = await SaveChangeAsync(course, userId, CourseAuditChange.Created, cancellationToken);
        if (saved.Error is { } error)
            return error;

        return ToDto(course);
    }

    public Task<Result> ArchiveAsync(
        Guid courseId,
        CancellationToken cancellationToken = default) =>
        ExecuteAsync(() => ArchiveCoreAsync(courseId, cancellationToken), Result.Failure, cancellationToken);

    private async Task<Result> ArchiveCoreAsync(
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
        var authorization = await _authorization.CanArchiveAsync(userId, courseId, cancellationToken);
        if (authorization.IsFailure)
            return authorization.Error!;

        if (!authorization.Value)
        {
            if (_courseAudit is not null)
                await RecordDenialAsync("course.archive", _courseAudit.RecordArchiveDeniedAsync, cancellationToken);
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

        return await SaveChangeAsync(course, userId, CourseAuditChange.Archived, cancellationToken);
    }

    private async Task<Result> SaveChangeAsync(Course course, Guid actorId, CourseAuditChange change, CancellationToken ct)
    {
        IDbContextTransaction? transaction = null;
        var committed = false;
        var commitAttempted = false;
        try
        {
            if (ct.IsCancellationRequested)
                return await Task.FromCanceled<Result>(ct);

            if (_courseAudit is null)
                return Error.Unavailable("Course change could not be recorded.");

            transaction = await _context.BeginTransactionAsync(ct);
            try
            {
                await _context.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex) when (
                change == CourseAuditChange.Created && ex.InnerException is PostgresException
                {
                    SqlState: PostgresErrorCodes.UniqueViolation,
                    ConstraintName: "IX_Courses_Code"
                })
            {
                return Error.Conflict("Course code already exists.");
            }
            catch (DbUpdateConcurrencyException) when (change == CourseAuditChange.Archived)
            {
                return Error.Conflict("Course was modified concurrently. Please retry.");
            }

            var recorded = await _courseAudit.RecordChangeAsync(
                change, course.Id, actorId, transaction.GetDbTransaction(), ct);
            if (ct.IsCancellationRequested)
                return await Task.FromCanceled<Result>(ct);

            if (!recorded)
                return Error.Unavailable("Course change could not be recorded.");

            commitAttempted = true;
            await transaction.CommitAsync(ct);
            committed = true;
            return Result.Success();
        }
        catch (Exception error) when (IsDependencyUnavailable(error))
        {
            if (ct.IsCancellationRequested)
                return await Task.FromCanceled<Result>(ct);

            return Error.Unavailable(commitAttempted
                ? "Course change commit could not be confirmed."
                : "Course change could not be recorded.");
        }
        finally
        {
            Exception? disposalError = null;
            Exception? trackerError = null;
            if (transaction is not null)
            {
                try
                {
                    await transaction.DisposeAsync();
                }
                catch (Exception error)
                {
                    disposalError = error;
                }
            }

            if (!committed)
            {
                try
                {
                    _context.ClearChangeTracker();
                }
                catch (Exception error)
                {
                    trackerError = error;
                }
            }

            if (disposalError is not null || trackerError is not null)
            {
                // The request scope owns the context. This service must stop using it.
                _contextUnavailable = true;
                var commitState = committed ? "confirmed" : commitAttempted ? "unconfirmed" : "not attempted";
                if (disposalError is not null)
                    LogCleanupFailure("transaction disposal", commitState, disposalError);
                if (trackerError is not null)
                    LogCleanupFailure("change tracker clear", commitState, trackerError);
            }
        }
    }

    private void LogCleanupFailure(string step, string commitState, Exception error)
    {
        try
        {
            _logger?.LogError("ACC-01 {CleanupStep} failed. Commit state: {CommitState}. Error type: {ErrorType}.",
                step, commitState, error.GetType().Name);
        }
        catch (Exception)
        {
            // Reporting is best effort and must preserve the primary outcome.
        }
    }

    public Task<Result<CourseDto>> GetCourseAsync(
        Guid courseId,
        CancellationToken cancellationToken = default) =>
        ExecuteAsync(() => GetCourseCoreAsync(courseId, cancellationToken), Result<CourseDto>.Failure, cancellationToken);

    private async Task<Result<CourseDto>> GetCourseCoreAsync(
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
        var authorization = await _authorization.CanViewAsync(userId, courseId, cancellationToken);
        if (authorization.IsFailure)
            return authorization.Error!;

        if (!authorization.Value)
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

    public Task<Result<IReadOnlyList<CourseDto>>> GetCoursesAsync(
        CancellationToken cancellationToken = default) =>
        ExecuteAsync(() => GetCoursesCoreAsync(cancellationToken), Result<IReadOnlyList<CourseDto>>.Failure, cancellationToken);

    private async Task<Result<IReadOnlyList<CourseDto>>> GetCoursesCoreAsync(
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
            var authorization = await _authorization.CanViewAsync(userId, course.Id, cancellationToken);
            if (authorization.IsFailure)
                return authorization.Error!;

            if (authorization.Value)
            {
                visible.Add(ToDto(course));
            }
        }

        return Result<IReadOnlyList<CourseDto>>.Success(visible);
    }

    private async Task<TResult> ExecuteAsync<TResult>(
        Func<Task<TResult>> operation, Func<Error, TResult> unavailable, CancellationToken ct)
    {
        if (_contextUnavailable)
            return ct.IsCancellationRequested
                ? await Task.FromCanceled<TResult>(ct)
                : unavailable(CourseDataUnavailable());

        try
        {
            return await operation();
        }
        catch (Exception error) when (IsDependencyUnavailable(error))
        {
            if (ct.IsCancellationRequested)
                return await Task.FromCanceled<TResult>(ct);

            return unavailable(CourseDataUnavailable());
        }
    }

    private static Error CourseDataUnavailable() => Error.Unavailable("Course data is temporarily unavailable.");

    private async Task RecordDenialAsync(string action, Func<Task> record, CancellationToken ct)
    {
        try
        {
            await record();
        }
        catch (Exception error) when (IsDependencyUnavailable(error))
        {
            _logger?.LogWarning("ACC-01 denial Audit for {Action} could not be recorded.", action);
            if (ct.IsCancellationRequested)
                await Task.FromCanceled(ct);
        }
    }

    private static bool IsDependencyUnavailable(Exception error) => error switch
    {
        TimeoutException => true,
        PostgresException postgres => postgres.IsTransient || postgres.SqlState is
            PostgresErrorCodes.InsufficientPrivilege or PostgresErrorCodes.InvalidCatalogName or
            PostgresErrorCodes.InvalidSchemaName or PostgresErrorCodes.TransactionResolutionUnknown or
            PostgresErrorCodes.StatementCompletionUnknown,
        NpgsqlException { InnerException: IOException or SocketException } => true,
        DbException { IsTransient: true } => true,
        DbUpdateConcurrencyException => false,
        DbUpdateException { InnerException: { } cause } => IsDependencyUnavailable(cause),
        InvalidOperationException { InnerException: DbException or TimeoutException } wrapper =>
            IsDependencyUnavailable(wrapper.InnerException!),
        _ => false
    };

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
