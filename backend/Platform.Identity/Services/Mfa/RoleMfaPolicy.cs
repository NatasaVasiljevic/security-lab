using Microsoft.Extensions.Options;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Mfa;
using Platform.Identity.Options.Mfa;

namespace Platform.Identity.Services.Mfa;

public sealed class RoleMfaPolicy(IOptions<MfaPolicyOptions> options) : IMfaPolicy
{
    public bool IsRequiredFor(AccountRole role) =>
        options.Value.RequiredForRoles.Contains(role.ToString());
}
