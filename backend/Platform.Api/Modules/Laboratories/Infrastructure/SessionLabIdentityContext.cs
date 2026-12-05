using Platform.Api.Modules.Laboratories.Application;
using SessionIdentity = Platform.Identity.Interfaces.Sessions.IIdentityContext;

namespace Platform.Api.Modules.Laboratories.Infrastructure;

public sealed class SessionLabIdentityContext(SessionIdentity session) : IIdentityContext
{
    public bool IsAuthenticated =>
        session.Current is { IsAuthenticated: true, UserId: { } id } && id != Guid.Empty;

    public string? UserId => IsAuthenticated ? session.Current!.UserId!.Value.ToString("D") : null;

    public PlatformRole? Role => null;
}