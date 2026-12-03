using Platform.Api.Modules.Access;

namespace Platform.Api.Modules.Administration.Api;

/// <summary>Runs after central Access; bounds unknown/chunked bodies before DTO binding too.</summary>
public sealed class AdministrationBodyLimitMiddleware(RequestDelegate next)
{
    internal const int MaximumBytes = 16 * 1024;

    public async Task InvokeAsync(HttpContext http)
    {
        if (!AdministrationRequestIdentity.AppliesTo(http) || HttpMethods.IsGet(http.Request.Method))
        { await next(http); return; }

        var original = http.Request.Body;
        await using var bounded = new MemoryStream(MaximumBytes + 1);
        var chunk = new byte[4096];
        while (true)
        {
            var remaining = MaximumBytes + 1 - (int)bounded.Length;
            var read = await CourseworkDependency.ReadAsync(() =>
                original.ReadAsync(chunk.AsMemory(0, Math.Min(chunk.Length, remaining)), http.RequestAborted));
            if (read.IsFailed || http.RequestAborted.IsCancellationRequested)
            { http.Response.StatusCode = 400; return; }
            if (read.ValueOrDefault == 0) break;
            bounded.Write(chunk.AsSpan(0, read.ValueOrDefault));
            if (bounded.Length > MaximumBytes) { http.Response.StatusCode = 413; return; }
        }
        bounded.Position = 0;
        http.Request.Body = bounded;
        try { await next(http); }
        finally { http.Request.Body = original; }
    }
}
