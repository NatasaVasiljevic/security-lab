using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Primitives;
using Platform.Access.Domain.Constants;
using Platform.Access.Middleware;
using Platform.Audit.Application.CourseView;
using Platform.Audit.Contracts;

namespace Platform.Api.Modules.Audit;

/// <summary>
/// AUD-06: <c>GET /api/courses/{courseId}/audit-events</c>, HTTP adapter (S-14) over the S-15 protected
/// query <see cref="ICourseAuditViewQueryService"/> (#450). Joint candidate with ACC-07 (#441): an assistant
/// reads the course audit only while a valid <c>audit.events.read</c> delegation exists.
/// <para>
/// Order: Access middleware decides first (RequireAccess, subject from the server-side session, #433),
/// so an outsider never learns anything about filters. S-15 then resolves the caller and evaluates the
/// same action again on every call, reads one bounded page, records <c>audit.events.viewed</c> and only
/// then releases the page. This adapter only maps the S-15 result table (S15-COURSE-AUDIT-VIEW-QUERY.md):
/// Ok 200 (no-store, allowlisted DTO), Unauthenticated 401, Forbidden 403, Invalid 400, Unavailable 503.
/// </para>
/// <para>
/// SEC-04 (S-14): between the Access decision and S-15, one account gets a bounded number of views per
/// window (<see cref="CourseAuditRateLimiter"/>); over it the answer is 429 with <c>Retry-After</c>, no
/// query and no <c>audit.events.viewed</c> record.
/// </para>
/// <para>
/// No exceptions (#336): S-15 returns typed results, every response is built without throwing, and a
/// caller-requested cancellation propagates. Responses carry no event details, rejected values or
/// exception text. The course comes only from the route, never from a filter.
/// </para>
/// </summary>
public static class CourseAuditEventsEndpoint
{
    public const string Pattern = "/api/courses/{" + CourseIdParameter + ":guid}/audit-events";

    private const string CourseIdParameter = "courseId";

    /// <summary>Query-string filters passed to S-07 through S-15; anything else is ignored.</summary>
    private static readonly string[] FilterNames =
        ["type", "outcome", "actorId", "from", "to", "correlationId", "page", "pageSize"];

    // Enums as lower-case names ("success", "user"), the spelling the outcome filter accepts.
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) }
    };

    public static string For(Guid courseId) => $"/api/courses/{courseId:D}/audit-events";

    public static IEndpointRouteBuilder MapCourseAuditEvents(this IEndpointRouteBuilder app)
    {
        app.MapGet(Pattern, HandleAsync)
            .RequireAccess(
                AccessActions.AuditEventsRead.Id,
                AccessActions.AuditEventsRead.ResourceType,
                CourseIdParameter);
        return app;
    }

    private static async Task<IResult> HandleAsync(
        Guid courseId,
        HttpContext http,
        [FromServices] ICourseAuditViewQueryService views,
        [FromServices] ICorrelationContext correlation,
        [FromServices] IAccessSubjectProvider subjects,
        [FromServices] CourseAuditRateLimiter limiter,
        [FromServices] ILoggerFactory loggers)
    {
        var correlationId = correlation.CorrelationId ?? string.Empty;

        // SEC-04 (S-14): per-account limit. The middleware has already allowed the caller, so a refused
        // caller never gets here and cannot use up a teacher's budget. It runs before the filters and S-15:
        // refused filters count too, and a limited request reads nothing and records no view.
        if (await AccountOfAsync(http, subjects) is { } accountId
            && limiter.TryAcquire(accountId) is { Allowed: false } limited)
        {
            LogRateLimited(loggers, correlationId);
            return Problem(
                StatusCodes.Status429TooManyRequests, "Too Many Requests", correlationId, null, limited.RetryAfterSeconds);
        }

        // S-07 receives one value per filter, so a repeated filter is refused here. Access has already
        // allowed the caller (middleware), so this 400 is never an answer to an outsider.
        var repeated = FilterNames
            .Where(name => http.Request.Query.TryGetValue(name, out var values) && values.Count > 1)
            .Select(name => new FilterError(name, nameof(CourseAuditQueryErrorCode.InvalidFormat)))
            .ToArray();
        if (repeated.Length > 0)
            return Problem(StatusCodes.Status400BadRequest, "Bad Request", correlationId, repeated);

        var result = await views.QueryAsync(ReadQuery(courseId, http.Request.Query), http.RequestAborted);

        switch (result.Status)
        {
            case CourseAuditViewQueryStatus.Ok when result.Page is { } page:
                http.Response.Headers.CacheControl = "no-store";
                return Results.Json(page, Json);

            case CourseAuditViewQueryStatus.Unauthenticated:
                return new AccessDeniedResult(true, correlationId);

            case CourseAuditViewQueryStatus.Forbidden:
                return new AccessDeniedResult(false, correlationId);

            case CourseAuditViewQueryStatus.Invalid when result.Errors.Count > 0:
                return Problem(
                    StatusCodes.Status400BadRequest,
                    "Bad Request",
                    correlationId,
                    result.Errors
                        .Select(error => new FilterError(
                            JsonNamingPolicy.CamelCase.ConvertName(error.Field.ToString()),
                            error.Code.ToString()))
                        .ToArray());

            default:
                return Problem(StatusCodes.Status503ServiceUnavailable, "Service Unavailable", correlationId, null);
        }
    }

    // Raw values only; S-07 parses, bounds and normalizes them after S-15 authorized the caller.
    private static CourseAuditQuery ReadQuery(Guid courseId, IQueryCollection query) =>
        new(
            courseId,
            Raw(query, "type"),
            Raw(query, "outcome"),
            Raw(query, "actorId"),
            Raw(query, "from"),
            Raw(query, "to"),
            Raw(query, "correlationId"),
            Raw(query, "page"),
            Raw(query, "pageSize"));

    private static string? Raw(IQueryCollection query, string name) =>
        query.TryGetValue(name, out StringValues values) && values.Count == 1 ? values[0] : null;

    private static IResult Problem(
        int status, string title, string correlationId, FilterError[]? errors, int? retryAfterSeconds = null)
    {
        var extensions = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["correlationId"] = correlationId
        };
        if (errors is { Length: > 0 })
            extensions["errors"] = errors;

        return new NoStoreResult(Results.Problem(
            statusCode: status,
            title: title,
            type: "about:blank",
            extensions: extensions), retryAfterSeconds);
    }

    /// <summary>
    /// The account the Access middleware has just allowed, from the same trusted subject provider S-15
    /// uses (the validated session is reused within the request). No account means no limit here:
    /// S-15 resolves the caller again and refuses it, so such a request still reads nothing.
    /// </summary>
    private static async ValueTask<Guid?> AccountOfAsync(HttpContext http, IAccessSubjectProvider subjects)
    {
        try
        {
            var subject = await subjects.GetSubjectResultAsync(http, http.RequestAborted);
            return subject is { Error: null, Value: { } value }
                   && Guid.TryParse(value.Id, out var accountId) && accountId != Guid.Empty
                ? accountId
                : null;
        }
        catch (OperationCanceledException) when (http.RequestAborted.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // #336: a failing dependency is not a limit decision; S-15 refuses an unresolved caller.
            return null;
        }
    }

    // SEC-04: the account ID is not logged; the correlation ID links the refusal to the request.
    private static void LogRateLimited(ILoggerFactory loggers, string correlationId) =>
        loggers.CreateLogger(typeof(CourseAuditEventsEndpoint)).LogWarning(
            new EventId(RateLimitedEventId), "audit.course_view.rate_limited correlationId={CorrelationId}", correlationId);

    /// <summary>Log event of a request refused by the SEC-04 limit (429).</summary>
    public const int RateLimitedEventId = 6303;

    /// <summary>One refused filter: its name and a stable code, never the rejected value.</summary>
    private sealed record FilterError(
        [property: JsonPropertyName("field")] string Field,
        [property: JsonPropertyName("code")] string Code);

    /// <summary>Same 401/403 body as AccessControlMiddleware, so the handler adds no distinguishable answer.</summary>
    private sealed class AccessDeniedResult(bool unauthenticated, string correlationId) : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext) =>
            AccessProblemDetailsWriter.WriteAsync(httpContext, unauthenticated, correlationId);
    }

    /// <summary>Error bodies are never cached either. A 429 also says when to retry (at least 1 s).</summary>
    private sealed class NoStoreResult(IResult inner, int? retryAfterSeconds = null) : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext)
        {
            httpContext.Response.Headers.CacheControl = "no-store";
            if (retryAfterSeconds is { } seconds)
                httpContext.Response.Headers.RetryAfter = Math.Max(1, seconds).ToString(CultureInfo.InvariantCulture);
            return inner.ExecuteAsync(httpContext);
        }
    }
}
