using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Models.Sessions;

// IDN-22 TIM 09
namespace Platform.Tests.SessionSecurity.TestDoubles;

/// <summary>Hand-written <see cref="IIdentityContext"/> with a fixed caller, as the session check would set it.</summary>
internal sealed class FixedIdentityContext(CallerIdentity? current) : IIdentityContext
{
    public CallerIdentity? Current { get; } = current;
}
