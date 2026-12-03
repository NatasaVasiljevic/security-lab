using Platform.Api.Modules.Access;
using Platform.Access.Middleware;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Api.Services.Identity;
using Platform.Identity.Services.Sessions;

namespace Platform.Api.Modules.Administration.Api;

public sealed record AdministrationEndpointMetadata;

public static class AdministrationRequestIdentity
{
    internal static readonly object ActorKey = new();
    internal static readonly object IdentityUnavailableKey = new();
    public static bool AppliesTo(HttpContext http) => http.GetEndpoint()?.Metadata.GetMetadata<AdministrationEndpointMetadata>() is not null ||
        http.GetEndpoint()?.Metadata.GetMetadata<Platform.Api.Modules.Access.Api.AttemptEndpointMetadata>() is not null;

    public static bool AddAdministrationRequestIdentity(this IServiceCollection services)
    {
        var original = services.LastOrDefault(d => !d.IsKeyedService && d.ServiceType == typeof(IAccessSubjectProvider));
        if (original is null) return false;
        services.Remove(original);
        services.Add(new ServiceDescriptor(typeof(OriginalProvider), sp => new OriginalProvider(
            (IAccessSubjectProvider)(original.ImplementationInstance ?? original.ImplementationFactory?.Invoke(sp) ??
                ActivatorUtilities.CreateInstance(sp, original.ImplementationType!)), original.ImplementationInstance is null), original.Lifetime));
        services.AddScoped<IAccessSubjectProvider>(sp => new AdministrationSubjectProvider(
            sp.GetRequiredService<OriginalProvider>().Value, sp.GetRequiredService<AdministrationSessions>(),
            sp.GetRequiredService<ILogger<AdministrationSubjectProvider>>()));
        return true;
    }

    private sealed class OriginalProvider(IAccessSubjectProvider value, bool ownsValue) : IDisposable
    {
        public IAccessSubjectProvider Value => value;
        public void Dispose() { if (ownsValue) (Value as IDisposable)?.Dispose(); }
    }
}

public sealed class AdministrationSubjectProvider(IAccessSubjectProvider inner, AdministrationSessions sessions,
    ILogger<AdministrationSubjectProvider> logger) : IAccessSubjectProvider
{
    public async ValueTask<SubjectRef?> GetSubjectAsync(HttpContext http, CancellationToken cancellationToken = default)
    {
        if (!AdministrationRequestIdentity.AppliesTo(http)) return await inner.GetSubjectAsync(http, cancellationToken);
        http.Items.Remove(AdministrationRequestIdentity.ActorKey);
        var validation = await sessions.CheckAsync(http.Request.Cookies[SessionCookie.Name], cancellationToken);
        if (validation.Status == PortStatus.Unavailable && !cancellationToken.IsCancellationRequested)
        {
            http.Items[AdministrationRequestIdentity.IdentityUnavailableKey] = true;
            logger.LogWarning("ADM-08 session provider unavailable. CorrelationId: {CorrelationId}", http.TraceIdentifier);
        }
        if (validation.Value is not { } session || cancellationToken.IsCancellationRequested) return null;
        http.Items[AdministrationRequestIdentity.ActorKey] = session.UserId;
        return new(session.UserId.ToString("D"), AccountState.Active);
    }
}
