using Platform.Identity.Models.Sessions;

namespace Platform.Identity.Interfaces.Sessions;

public interface IIdentityContext
{
    CallerIdentity? Current { get; }
}
