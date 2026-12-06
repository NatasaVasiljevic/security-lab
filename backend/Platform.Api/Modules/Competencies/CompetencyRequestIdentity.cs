using Platform.Access.Middleware;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;

namespace Platform.Api.Modules.Competencies;

public static class CompetencyRequestIdentity
{
    // Match metadata rather than the shared /api/laboratories URL prefix.
    public static bool AppliesTo(HttpContext http) =>
        http.GetEndpoint()?.Metadata.GetMetadata<IAccessRequirementMetadata>()?.Action
            == CompetencyLinkActions.Entry;

    // Call after shared Access/Identity registrations, before building the host.
    public static bool TryAddPrg04RequestIdentity(this IServiceCollection? services)
    {
        var original = services?.LastOrDefault(descriptor =>
            descriptor.ServiceType == typeof(IAccessSubjectProvider) && !descriptor.IsKeyedService);
        if (services is null || original is null) return false;

        services.Remove(original);
        services.Add(new ServiceDescriptor(typeof(OriginalProvider), provider => new OriginalProvider(
            original.ImplementationInstance as IAccessSubjectProvider ??
            original.ImplementationFactory?.Invoke(provider) as IAccessSubjectProvider ??
            (original.ImplementationType is { } type ? ActivatorUtilities.CreateInstance(provider, type) as IAccessSubjectProvider : null),
            original.ImplementationInstance is null), original.Lifetime));
        services.AddScoped<IAccessSubjectProvider>(provider => new CompetencySubjectProvider(
            provider.GetRequiredService<OriginalProvider>().Value,
            provider.GetRequiredService<Prg04SessionIdentity>()));
        return true;
    }

    private sealed class OriginalProvider(IAccessSubjectProvider? value, bool ownsValue) : IDisposable
    {
        public IAccessSubjectProvider? Value => value;
        public void Dispose() { if (ownsValue) (Value as IDisposable)?.Dispose(); }
    }
}

public sealed class CompetencySubjectProvider(IAccessSubjectProvider? inner, Prg04SessionIdentity identity)
    : IAccessSubjectProvider
{
    public async ValueTask<SubjectRef?> GetSubjectAsync(HttpContext http,
        CancellationToken cancellationToken = default)
    {
        if (!CompetencyRequestIdentity.AppliesTo(http))
            return inner is null ? null : await inner.GetSubjectAsync(http, cancellationToken);

        // Reuse the handlers' exact session, nonempty handle and active-account checks.
        var result = await identity.ResolveAsync(http, cancellationToken);
        return result.IsAuthenticated ? new SubjectRef(result.UserId.ToString("D"), AccountState.Active) : null;
    }
}
