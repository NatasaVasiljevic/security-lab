using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Platform.Api.Middleware;

public static class EvaluatorKeyNoStoreMiddlewareExtensions
{
    public static IApplicationBuilder UseEvaluatorKeyNoStore(this IApplicationBuilder app)
    {
        // Must run before CSRF so rejected requests also receive no-store.
        return app.Use(async (context, next) =>
        {
            if (HttpMethods.IsPut(context.Request.Method) &&
                context.Request.Path.StartsWithSegments("/api/labs") &&
                context.Request.Path.Value?.TrimEnd('/').EndsWith("/evaluator-key", StringComparison.OrdinalIgnoreCase) == true)
            {
                context.Response.OnStarting(() =>
                {
                    context.Response.Headers.CacheControl = "no-store";
                    return Task.CompletedTask;
                });
            }

            await next(context);
        });
    }
}
