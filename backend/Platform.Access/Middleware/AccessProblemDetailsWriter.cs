using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Platform.Access.Middleware;

public static class AccessProblemDetailsWriter
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static async Task WriteAsync(
        HttpContext context,
        bool unauthenticated,
        string correlationId)
    {
        var statusCode = unauthenticated
            ? StatusCodes.Status401Unauthorized
            : StatusCodes.Status403Forbidden;

        var problem = new ProblemDetails
        {
            Status = statusCode,
            Title = unauthenticated
                ? "Unauthorized"
                : "Forbidden",
            Type = "about:blank",
        };

        problem.Extensions["correlationId"] = correlationId;

        context.Response.Clear();
        context.Response.StatusCode = statusCode;
        context.Response.ContentType = "application/problem+json";
        context.Response.Headers.CacheControl = "no-store";
        if (context.RequestAborted.IsCancellationRequested)
        {
            return;
        }

        await JsonSerializer.SerializeAsync(
            context.Response.Body,
            problem,
            JsonOptions,
            context.RequestAborted);
    }
}