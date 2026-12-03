using System.Data.Common;
using Microsoft.Extensions.Logging;
using Team21.Acc.Core.Common;
using Team21.Acc.Core.Groups;
using Team21.Acc.Core.Groups.Visibility;
using Team21.Acc.Core.Groups.Visibility.Interfaces;
using Team21.Acc.Core.Interfaces;

namespace Team21.Acc.Infrastructure.Groups.Services;

/// <summary>
/// Server-side material visibility (ACC-06). The course and groups always come from the material's
/// rule, never from the request. Rights are read again on every call. In an archived course only the
/// teacher and a reviewing assistant still see materials.
/// <para>
/// Dependency failures are handled only at each reader call and only for supported technical failures
/// (see <see cref="IsTechnicalFailure"/>): the call ends with an Internal error with a fixed message and
/// only the exception type is logged. It is never an allow and never an empty list. Any other exception,
/// such as a programming defect, and the caller's own cancellation keep propagating.
/// A technical failure of the denial audit sink does not change the decision: the denial stays NotFound
/// and the lost audit record is logged.
/// </para>
/// </summary>
public class MaterialVisibilityService : IMaterialVisibilityService
{
    private static readonly IReadOnlySet<Guid> NoGroups = new HashSet<Guid>();
    private const string UnavailableMessage = "Material visibility is temporarily unavailable.";

    private readonly ICurrentActor _actor;
    private readonly ICorrelationContext _correlation;
    private readonly IAccountStatusReader _accounts;
    private readonly ICourseMembershipReader _courseMembers;
    private readonly ICourseStateReader _courseStates;
    private readonly IMaterialAccessRuleReader _rules;
    private readonly IGroupMembershipReader _groups;
    private readonly IVisibilityAuditWriter _audit;
    private readonly TimeProvider _time;
    private readonly ILogger<MaterialVisibilityService> _logger;

    public MaterialVisibilityService(
        ICurrentActor actor,
        ICorrelationContext correlation,
        IAccountStatusReader accounts,
        ICourseMembershipReader courseMembers,
        ICourseStateReader courseStates,
        IMaterialAccessRuleReader rules,
        IGroupMembershipReader groups,
        IVisibilityAuditWriter audit,
        TimeProvider time,
        ILogger<MaterialVisibilityService> logger)
    {
        _actor = actor;
        _correlation = correlation;
        _accounts = accounts;
        _courseMembers = courseMembers;
        _courseStates = courseStates;
        _rules = rules;
        _groups = groups;
        _audit = audit;
        _time = time;
        _logger = logger;
    }

    public async Task<Result> CanAccessAsync(MaterialRef? material, MaterialAction action, CancellationToken ct = default)
    {
        if (_actor.UserId is not { } userId)
            return Error.Unauthorized("Sign in to see materials.");

        if (material is null)
            return Error.NotFound("Material not found.");

        if (!Enum.IsDefined(action))
            return await DenyMaterialAsync(userId, null, material, action, DenialReason.UnknownAction, ct);

        var status = await ReadAsync(() => _accounts.GetStatusAsync(userId, ct), ct);
        if (status.IsFailure)
            return status.Error!;
        if (status.Value != AccountStatus.Active)
            return await DenyMaterialAsync(userId, null, material, action, DenialReason.AccountNotActive, ct);

        var found = await ReadAsync(() => _rules.FindAsync(material, ct), ct);
        if (found.IsFailure)
            return found.Error!;
        if (found.Value is not { } rule)
            return await DenyMaterialAsync(userId, null, material, action, DenialReason.NoRule, ct);

        var member = await ReadAsync(() => _courseMembers.FindAsync(userId, rule.CourseId, ct), ct);
        if (member.IsFailure)
            return member.Error!;
        if (member.Value is not { Active: true } membership || membership.CourseId != rule.CourseId)
            return await DenyMaterialAsync(userId, rule.CourseId, material, action, DenialReason.NotCourseMember, ct);

        var state = await ReadAsync(() => _courseStates.GetStateAsync(rule.CourseId, ct), ct);
        if (state.IsFailure)
            return state.Error!;
        if (CheckCourse(state.Value, membership) is { } courseDenial)
            return await DenyMaterialAsync(userId, rule.CourseId, material, action, courseDenial, ct);

        if (SeesAll(membership))
            return Result.Success();

        var groupIds = NoGroups;
        if (rule.Visibility == MaterialVisibility.RestrictedToGroups)
        {
            var groups = await ActiveGroupIdsAsync(userId, rule.CourseId, ct);
            if (groups.IsFailure)
                return groups.Error!;
            groupIds = groups.Value!;
        }

        var reason = Check(rule, groupIds);
        return reason is null
            ? Result.Success()
            : await DenyMaterialAsync(userId, rule.CourseId, material, action, reason.Value, ct);
    }

    public async Task<Result<IReadOnlyList<MaterialRef>>> FilterVisibleAsync(Guid courseId, CancellationToken ct = default)
    {
        if (_actor.UserId is not { } userId)
            return Error.Unauthorized("Sign in to see materials.");

        var status = await ReadAsync(() => _accounts.GetStatusAsync(userId, ct), ct);
        if (status.IsFailure)
            return status.Error!;
        if (status.Value != AccountStatus.Active)
            return await DenyCourseAsync(userId, courseId, DenialReason.AccountNotActive, ct);

        var member = await ReadAsync(() => _courseMembers.FindAsync(userId, courseId, ct), ct);
        if (member.IsFailure)
            return member.Error!;
        if (member.Value is not { Active: true } membership || membership.CourseId != courseId)
            return await DenyCourseAsync(userId, courseId, DenialReason.NotCourseMember, ct);

        var state = await ReadAsync(() => _courseStates.GetStateAsync(courseId, ct), ct);
        if (state.IsFailure)
            return state.Error!;
        if (CheckCourse(state.Value, membership) is { } courseDenial)
            return await DenyCourseAsync(userId, courseId, courseDenial, ct);

        var listed = await ReadAsync(() => _rules.ListByCourseAsync(courseId, ct), ct);
        if (listed.IsFailure)
            return listed.Error!;
        var rules = listed.Value!
            .Where(r => r.CourseId == courseId)
            .ToList();

        if (SeesAll(membership))
            return Result<IReadOnlyList<MaterialRef>>.Success(rules.Select(r => r.Material).ToList());

        var groupIds = NoGroups;
        if (rules.Any(r => r.Visibility == MaterialVisibility.RestrictedToGroups))
        {
            var groups = await ActiveGroupIdsAsync(userId, courseId, ct);
            if (groups.IsFailure)
                return groups.Error!;
            groupIds = groups.Value!;
        }

        var visible = rules
            .Where(r => Check(r, groupIds) is null)
            .Select(r => r.Material)
            .ToList();

        return Result<IReadOnlyList<MaterialRef>>.Success(visible);
    }

    // Teacher, or assistant with delegated review
    private static bool SeesAll(CourseMembership membership) =>
        membership.Role == CourseRole.Teacher
        || (membership.Role == CourseRole.Assistant && membership.CanReview);

    // null means the course is usable for this member
    private static DenialReason? CheckCourse(CourseState? state, CourseMembership membership) =>
        state switch
        {
            CourseState.Active => null,
            CourseState.Archived when SeesAll(membership) => null,
            CourseState.Archived => DenialReason.CourseArchived,
            _ => DenialReason.UnknownCourse
        };

    // null means visible
    private static DenialReason? Check(MaterialAccessRule rule, IReadOnlySet<Guid> groupIds) =>
        rule.Visibility switch
        {
            MaterialVisibility.CourseWide => null,
            MaterialVisibility.RestrictedToGroups when rule.AllowedGroupIds.Any(groupIds.Contains) => null,
            MaterialVisibility.RestrictedToGroups => DenialReason.NotInGroup,
            _ => DenialReason.UnknownVisibility
        };

    private async Task<Result<IReadOnlySet<Guid>>> ActiveGroupIdsAsync(Guid userId, Guid courseId, CancellationToken ct)
    {
        var groups = await ReadAsync(() => _groups.GroupsOfAsync(userId, courseId, ct), ct);
        if (groups.IsFailure)
            return groups.Error!;

        return groups.Value!
            .Where(g => g.CourseId == courseId)
            .Select(g => g.GroupId)
            .ToHashSet();
    }

    // Dependency boundary: one reader call. Only a supported technical failure becomes a Result failure.
    private async Task<Result<T>> ReadAsync<T>(Func<Task<T>> read, CancellationToken ct)
    {
        try
        {
            return Result<T>.Success(await read());
        }
        catch (Exception ex) when (IsTechnicalFailure(ex, ct))
        {
            _logger.LogWarning(
                "ACC-06 visibility dependency failed. ExceptionType: {ExceptionType}. CorrelationId: {CorrelationId}",
                ex.GetType().FullName, _correlation.CorrelationId);
            return Error.Internal(UnavailableMessage);
        }
    }

    /// <summary>
    /// Supported technical failures of a dependency: a database error, a timeout, an HTTP failure of a
    /// remote reader, a cancellation the caller did not ask for (a dependency timeout), or any exception
    /// that wraps one of these (EF Core wraps provider errors). Anything else, including the caller's own
    /// cancellation, is not handled here.
    /// </summary>
    private static bool IsTechnicalFailure(Exception ex, CancellationToken ct) =>
        ex switch
        {
            OperationCanceledException => !ct.IsCancellationRequested,
            DbException or TimeoutException or HttpRequestException => true,
            _ => ex.InnerException is { } inner && IsTechnicalFailure(inner, ct)
        };

    private async Task<Result> DenyMaterialAsync(
        Guid userId, Guid? courseId, MaterialRef material, MaterialAction action, DenialReason reason, CancellationToken ct)
    {
        await WriteDenialAsync(userId, courseId, material, action, reason, ct);
        return Error.NotFound("Material not found.");
    }

    private async Task<Error> DenyCourseAsync(Guid userId, Guid courseId, DenialReason reason, CancellationToken ct)
    {
        await WriteDenialAsync(userId, courseId, null, null, reason, ct);
        return Error.NotFound("Course not found.");
    }

    // The denial stands even when its audit record is lost; a lost record is logged, never turned into
    // an allow or into a different answer. Defects and caller cancellation still propagate.
    private async Task WriteDenialAsync(
        Guid userId, Guid? courseId, MaterialRef? material, MaterialAction? action, DenialReason reason, CancellationToken ct)
    {
        try
        {
            await _audit.WriteDenialAsync(
                new VisibilityDenial(userId, courseId, material, action, _time.GetUtcNow().UtcDateTime, reason, _correlation.CorrelationId),
                ct);
        }
        catch (Exception ex) when (IsTechnicalFailure(ex, ct))
        {
            _logger.LogError(
                "ACC-06 denial audit record lost. Reason: {Reason}. ExceptionType: {ExceptionType}. CorrelationId: {CorrelationId}",
                reason, ex.GetType().FullName, _correlation.CorrelationId);
        }
    }
}
