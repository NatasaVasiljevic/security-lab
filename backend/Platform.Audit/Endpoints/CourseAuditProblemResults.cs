using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Platform.Access.AspNet;

namespace Platform.Audit.Endpoints;

/// <summary>
/// One refused filter in a 400 response: the filter name and a stable code, never the value.
/// S-07 supplies them as <c>CourseAuditQueryField</c> and <c>CourseAuditQueryErrorCode</c>.
/// </summary>
internal sealed partial record CourseAuditFilterError
{
    /// <summary>Replaces a field name that is not an identifier.</summary>
    internal const string UnknownField = "filter";

    /// <summary>Replaces an error code that is not an identifier.</summary>
    internal const string UnknownCode = "Invalid";

    public CourseAuditFilterError(string field, string code)
    {
        // Only identifier-like names: a rejected input value can never be passed through here.
        // Anything else is replaced by a fixed name instead of failing (#336, no exception).
        Field = NamePattern().IsMatch(field ?? string.Empty) ? field! : UnknownField;
        Code = NamePattern().IsMatch(code ?? string.Empty) ? code! : UnknownCode;
    }

    public string Field { get; }

    public string Code { get; }

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9]{0,31}$", RegexOptions.CultureInvariant)]
    private static partial Regex NamePattern();
}

/// <summary>
/// Error responses of the course audit endpoint (AUD-06, S-14). Every response is problem+json with
/// <c>Cache-Control: no-store</c> and the request correlation ID, and carries no event data, no
/// course existence hint and no exception text. 401/403 reuse the Access writer, so a denial from
/// the handler looks exactly like a denial from AccessControlMiddleware (same body for K and L).
/// </summary>
internal static class CourseAuditProblemResults
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static IResult AccessDenied(bool unauthenticated, string correlationId) =>
        new AccessDeniedResult(unauthenticated, correlationId);

    public static IResult InvalidFilters(IEnumerable<CourseAuditFilterError> errors, string correlationId)
    {
        var list = errors.Select(error => new { field = error.Field, code = error.Code }).ToArray();

        // A 400 always names at least one refused filter: a generic one when none was given (#336).
        if (list.Length == 0)
            list = [new { field = CourseAuditFilterError.UnknownField, code = CourseAuditFilterError.UnknownCode }];

        return new ProblemResult(StatusCodes.Status400BadRequest, "Bad Request", correlationId, list);
    }

    public static IResult Unavailable(string correlationId) =>
        new ProblemResult(StatusCodes.Status503ServiceUnavailable, "Service Unavailable", correlationId, null);

    /// <summary>SEC-04: 429 with <c>Retry-After</c> in seconds; nothing about the limit or the account.</summary>
    public static IResult TooManyRequests(int retryAfterSeconds, string correlationId)
    {
        // Retry-After is at least one second (#336: a smaller value is raised, not refused).
        return new ProblemResult(
            StatusCodes.Status429TooManyRequests, "Too Many Requests", correlationId, null, Math.Max(1, retryAfterSeconds));
    }

    private sealed class AccessDeniedResult(bool unauthenticated, string correlationId) : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext) =>
            AccessProblemDetailsWriter.WriteAsync(httpContext, unauthenticated, correlationId);
    }

    private sealed class ProblemResult(
        int status, string title, string correlationId, object? errors, int? retryAfterSeconds = null) : IResult
    {
        public async Task ExecuteAsync(HttpContext httpContext)
        {
            var problem = new ProblemDetails { Status = status, Title = title, Type = "about:blank" };
            problem.Extensions["correlationId"] = correlationId;
            if (errors is not null)
                problem.Extensions["errors"] = errors;

            httpContext.Response.Clear();
            httpContext.Response.StatusCode = status;
            httpContext.Response.ContentType = "application/problem+json";
            httpContext.Response.Headers.CacheControl = "no-store";
            if (retryAfterSeconds is { } seconds)
                httpContext.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);

            await JsonSerializer.SerializeAsync(
                httpContext.Response.Body, problem, Json, httpContext.RequestAborted);
        }
    }
}
