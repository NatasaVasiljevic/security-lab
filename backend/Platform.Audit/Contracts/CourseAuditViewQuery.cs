namespace Platform.Audit.Contracts;

/// <summary>The protected application query (AUD-06, S-15), not the low-level S-07 reader.</summary>
public interface ICourseAuditViewQueryService
{
    /// <summary>
    /// Resolves the caller and correlation from trusted server infrastructure on every call.
    /// Authorization precedes filter validation and storage. A page is returned only after its
    /// audit.events.viewed record is confirmed. Caller cancellation propagates without a page.
    /// </summary>
    Task<CourseAuditViewQueryResult> QueryAsync(
        CourseAuditQuery query, CancellationToken cancellationToken = default);
}

public enum CourseAuditViewQueryStatus
{
    Ok,
    Unauthenticated,
    Forbidden,
    Invalid,
    Unavailable
}

/// <summary>
/// Result of the protected view. No unsuccessful result carries a page or rejected input.
/// The future HTTP adapter maps Unauthenticated/Forbidden/Invalid/Unavailable to 401/403/400/503.
/// The 503 policy for a failed view record is the local fail-closed D5 proposal.
/// </summary>
public sealed record CourseAuditViewQueryResult
{
    private CourseAuditViewQueryResult(
        CourseAuditViewQueryStatus status,
        CourseAuditPage? page = null,
        IReadOnlyList<CourseAuditQueryError>? errors = null)
    {
        Status = status;
        Page = page;
        Errors = errors ?? [];
    }

    public CourseAuditViewQueryStatus Status { get; }
    public CourseAuditPage? Page { get; }
    public IReadOnlyList<CourseAuditQueryError> Errors { get; }

    public static CourseAuditViewQueryResult Ok(CourseAuditPage? page) =>
        page is null ? Unavailable : new(CourseAuditViewQueryStatus.Ok, page);

    public static CourseAuditViewQueryResult Invalid(IReadOnlyList<CourseAuditQueryError>? errors) =>
        errors is { Count: > 0 }
            ? new(CourseAuditViewQueryStatus.Invalid, errors: errors.ToArray())
            : Unavailable;

    public static CourseAuditViewQueryResult Unauthenticated { get; } = new(CourseAuditViewQueryStatus.Unauthenticated);
    public static CourseAuditViewQueryResult Forbidden { get; } = new(CourseAuditViewQueryStatus.Forbidden);
    public static CourseAuditViewQueryResult Unavailable { get; } = new(CourseAuditViewQueryStatus.Unavailable);
}
