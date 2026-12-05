using System.Net.Http.Headers;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Platform.Access.Middleware;
using Platform.Access.Composition;
using Platform.Access.Contracts;
using Platform.Access.Domain.Constants;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Api.Modules.Access.Integration;
using Platform.Api.Modules.Administration.Api;
using Platform.Identity.Services.Sessions;

namespace Platform.Api.Modules.Access.Api;

public sealed record AttemptEndpointMetadata;

public sealed class RuntimeAttemptService(IdentityAdministrationAccounts accounts, HttpAttemptStore store,
    IAccessDecision decisions, ILogger<AttemptRequestAudit> audit, TimeProvider clock, ILogger<AttemptService> logger,
    SharedMembershipAdapter memberships, AttemptReviewAuthorization proof)
{
    public AttemptService Value { get; } =
        new(accounts, store, decisions, new AttemptRequestAudit(audit), clock, logger, new AttemptPolicy(accounts, memberships, store), proof);
}

public static class AttemptEndpoints
{
    public const string EnabledSetting = "CourseworkAttempts:Enabled";
    public static CourseworkRegistration AddRuntimeAttempts(this IServiceCollection services, IConfiguration configuration)
    {
        var flag = CourseworkRegistration.ReadFlag(configuration, EnabledSetting);
        if (!flag.Enabled) return flag;
        if (string.IsNullOrWhiteSpace(configuration.GetConnectionString("Identity")))
            return new(false, "ACC-04 requires an Identity connection.");
        var rawUrl = configuration["CourseworkAttempts:ProviderBaseUrl"];
        var token = configuration["CourseworkAttempts:ProviderToken"];
        if (!Uri.TryCreate(rawUrl, UriKind.Absolute, out var uri) || uri.Scheme != "https" || !string.IsNullOrEmpty(uri.UserInfo) ||
            !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment) || !uri.AbsolutePath.EndsWith('/') ||
            string.IsNullOrWhiteSpace(token) || token.Length is < 32 or > 512 || token.Any(char.IsControl))
            return new(false, "ACC-04 requires a fixed HTTPS provider base URL ending in / and an external service token.");
        services.TryAddSingleton<IdentityAdministrationAccounts>();
        services.TryAddSingleton<AdministrationSessions>();
        services.AddHttpClient<HttpAttemptStore>(client =>
        {
            client.BaseAddress = uri;
            client.Timeout = TimeSpan.FromSeconds(5);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false });
        services.AddSingleton<SharedMembershipAdapter>();
        services.TryAddSingleton<AttemptReviewAuthorization>();
        services.AddSingleton<AttemptResourceAttributeResolver>();
        services.AddSingleton<IResourceAttributeResolver>(sp => sp.GetRequiredService<AttemptResourceAttributeResolver>());
        services.AddSingleton<RuntimeDraftPolicy>();
        services.AddAccessAction<RuntimeDraftPolicy>(new(AttemptPolicy.Update, ActionScope.Course, "attempt", false));
        // Central attempt.read and attempt.read.course consume the trusted ATT descriptor.
        services.AddScoped<RuntimeAttemptService>();
        return flag;
    }
    public static bool AddAttemptResourceResolution(this IServiceCollection services)
    {
        var descriptor = services.LastOrDefault(d => !d.IsKeyedService && d.ServiceType == typeof(IResourceDescriptorResolver));
        if (descriptor is null || descriptor.Lifetime != ServiceLifetime.Singleton) return false;
        services.Remove(descriptor);
        services.AddSingleton(sp => new AttemptResourceResolver.Original(
            (IResourceDescriptorResolver)(descriptor.ImplementationInstance ?? descriptor.ImplementationFactory?.Invoke(sp) ??
                ActivatorUtilities.CreateInstance(sp, descriptor.ImplementationType!)), descriptor.ImplementationInstance is null));
        services.AddSingleton<IResourceDescriptorResolver, AttemptResourceResolver>();
        return true;
    }
    public static void MapRuntimeAttempts(this WebApplication app)
    {
        var group = app.MapGroup("/api/resource-attempts").WithMetadata(new AttemptEndpointMetadata());
        group.AddEndpointFilter(async (ctx,next) =>
        {
            var h = ctx.HttpContext;
            if (h.Request.Method != "GET" && (h.Request.Headers["X-Coursework-Request"] != "1" ||
                (h.Request.Headers.TryGetValue("Origin",out var origin) && origin != $"{h.Request.Scheme}://{h.Request.Host}")))
                return Results.Json(new { code="INVALID_REQUEST" },statusCode:400);
            return await next(ctx);
        });
        group.MapGet("/{id}", async (Guid id,HttpContext h,RuntimeAttemptService service,AdministrationSessions sessions,CancellationToken ct)
            => await Execute(h,service,sessions,id,null,AttemptPolicy.Read,ct)).RequireAccess(AttemptPolicy.Read,"attempt","id");
        group.MapGet("/{id}/review", async (Guid id,HttpContext h,RuntimeAttemptService service,AdministrationSessions sessions,CancellationToken ct)
            => await Execute(h,service,sessions,id,null,AccessActions.AttemptReadCourse.Id,ct))
            .RequireAccess(AccessActions.AttemptReadCourse.Id,"attempt","id");
        group.MapPut("/{id}/answer", async (Guid id,UpdateDraftRequest input,HttpContext h,RuntimeAttemptService service,AdministrationSessions sessions,CancellationToken ct)
            => await Execute(h,service,sessions,id,input,AttemptPolicy.Update,ct)).RequireAccess(AttemptPolicy.Update,"attempt","id");
    }
    private static async Task<IResult> Execute(HttpContext h,RuntimeAttemptService service,AdministrationSessions sessions,
        Guid id,UpdateDraftRequest? input,string action,CancellationToken ct)
    {
        if (h.Items[AdministrationRequestIdentity.ActorKey] is not Guid actor) return Results.Unauthorized();
        var result = await service.Value.Execute(actor,id,input,h.TraceIdentifier,ct,
            cancel => sessions.CheckActorAsync(h.Request.Cookies[SessionCookie.Name],actor,cancel),action);
        return result.Status==200 ? Results.Ok(result.Value) : Results.Json(new
        { code=result.Status switch { 400=>"INVALID_REQUEST",401=>"AUTHENTICATION_REQUIRED",409=>"RESOURCE_CHANGED",503=>"DEPENDENCY_UNAVAILABLE",_=>"RESOURCE_UNAVAILABLE" } },statusCode:result.Status);
    }
}

public sealed class RuntimeDraftPolicy(IServiceScopeFactory scopes, ILogger<RuntimeDraftPolicy> logger) : IAccessPolicy
{
    public string Id=>"acc04.runtime.draft";
    public string Version=>"v1"; // central Access audit metadata format
    public async ValueTask<bool> EvaluateAsync(AccessRequest request,CancellationToken ct=default)
    {
        if (ct.IsCancellationRequested) return false;
        using var diagnostics = CourseworkDependency.Observe(logger, request.CorrelationId);
        await using var scope = scopes.CreateAsyncScope();
        var accounts = scope.ServiceProvider.GetService<IdentityAdministrationAccounts>();
        var memberships = scope.ServiceProvider.GetService<SharedMembershipAdapter>();
        var attempts = scope.ServiceProvider.GetService<HttpAttemptStore>();
        if (accounts is null || memberships is null || attempts is null)
        {
            logger.LogWarning("ACC-04 draft policy provider is not registered. CorrelationId: {CorrelationId}", request.CorrelationId);
            return false;
        }
        return await new AttemptPolicy(accounts, memberships, attempts).EvaluateAsync(request, ct);
    }
}

public sealed class AttemptRequestAudit(ILogger<AttemptRequestAudit> logger) : ISecurityAudit
{
    // Local diagnostic only. ATT v1 writes its mutation audit atomically and returns a receipt.
    public ValueTask<AuditWriteStatus> WriteAsync(SecurityEvent entry, CancellationToken ct = default)
    {
        logger.LogInformation("ACC04_REQUEST_AUDIT:{Audit}", System.Text.Json.JsonSerializer.Serialize(entry));
        return ValueTask.FromResult(AuditWriteStatus.Recorded);
    }
}
