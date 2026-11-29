using Platform.Identity.Enums;

namespace Platform.Identity.Interfaces.Mfa;

public interface IMfaPolicy
{
    bool IsRequiredFor(AccountRole role);
}
