using Microsoft.Extensions.DependencyInjection;
using Platform.Access.Composition;
using Platform.Access.Contracts;
using Platform.Audit.Composition;

namespace Platform.Membership.Tests.Testing;

/// <summary>
/// Prava javna kompozicija Access-a (Tim 3, AddAccessControl) sa politikom Tima 12 za
/// audit.events.read (AddAudit), nad zadatim čitačem članstva. Isto kao CourseAuditAccessDecisionTests
/// Tima 12, pa ACC-07 test proverava stvarnu odluku, a ne kopiju pravila.
/// </summary>
internal sealed class RealAccess : IAsyncDisposable
{
    private readonly ServiceProvider provider;

    private RealAccess(ServiceProvider provider)
    {
        this.provider = provider;
        Decision = provider.GetRequiredService<IAccessDecision>();
    }

    public IAccessDecision Decision { get; }

    public static RealAccess WithAuditPolicy(IMembershipReader memberships)
    {
        var services = new ServiceCollection();
        services.AddSingleton(memberships);
        services.AddAudit();
        services.AddAccessControl();
        return new RealAccess(services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true }));
    }

    public ValueTask DisposeAsync() => provider.DisposeAsync();
}
