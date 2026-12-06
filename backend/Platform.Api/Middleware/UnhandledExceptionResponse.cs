using Microsoft.AspNetCore.Diagnostics;

namespace Platform.Api.Middleware;

/// <summary>
/// ASN-07 (R-1, R-3): on the ASN-02 / ASN-07 routes an exception no endpoint turned into a result (database down,
/// timeout) becomes <c>503 service_unavailable</c> with only the correlation ID: no exception type, message, host,
/// port or stack trace, in every environment. The exception is logged with the same correlation ID,
/// and an aborted request is not answered. Other routes keep their own error handling.
/// </summary>
public static class UnhandledExceptionResponse
{
    public const string ErrorCode = "service_unavailable";

    public static IApplicationBuilder UseUnhandledExceptionResponse(this IApplicationBuilder app) =>
        app.UseWhen(
            context => AppliesTo(context.Request.Path),
            branch => branch.UseExceptionHandler(new ExceptionHandlerOptions
            {
                ExceptionHandler = WriteAsync,
                // Bez dvostrukog loga: izuzetak loguje WriteAsync, uz correlation ID.
                SuppressDiagnosticsCallback = _ => true
            }));

    // /api/me/assignments, /api/assignments/{id}/attempts, /api/courses/{id}/assignment-prerequisites
    public static bool AppliesTo(PathString path)
    {
        if (path.StartsWithSegments("/api/me/assignments"))
        {
            return true;
        }

        var segments = (path.Value ?? string.Empty).Split('/', StringSplitOptions.RemoveEmptyEntries);
        return segments.Length >= 4
            && segments[0] == "api"
            && ((segments[1] == "assignments" && segments[3] == "attempts")
                || (segments[1] == "courses" && segments[3] == "assignment-prerequisites"));
    }

    private static Task WriteAsync(HttpContext context)
    {
        // Detalj ide samo u log, uz isti correlation ID kao u odgovoru.
        var error = context.Features.Get<IExceptionHandlerFeature>()?.Error;
        context.RequestServices.GetRequiredService<ILoggerFactory>()
            .CreateLogger(typeof(UnhandledExceptionResponse))
            .LogError(
                error,
                "Dependency failure on {Path} ({ExceptionType}). CorrelationId {CorrelationId}",
                context.Request.Path.Value,
                error?.GetType().Name,
                context.TraceIdentifier);

        context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        context.Response.Headers.CacheControl = "no-store";
        return context.Response.WriteAsJsonAsync(new UnhandledExceptionBody(ErrorCode, context.TraceIdentifier));
    }
}

public sealed record UnhandledExceptionBody(string Error, string CorrelationId);
