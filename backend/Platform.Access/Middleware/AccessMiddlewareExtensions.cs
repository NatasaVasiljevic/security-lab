using Microsoft.AspNetCore.Builder;

namespace Platform.Access.Middleware;

public static class AccessMiddlewareExtensions
{
    public static IApplicationBuilder UseAccessControl(
        this IApplicationBuilder app)
    {
        return app.UseMiddleware<AccessControlMiddleware>();
    }
}
