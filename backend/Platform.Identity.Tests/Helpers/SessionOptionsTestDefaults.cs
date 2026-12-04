using Microsoft.Extensions.Options;
using Platform.Identity.Options.Sessions;

namespace Platform.Identity.Tests.Helpers;

public static class SessionOptionsTestDefaults
{
    public static IOptions<SessionOptions> Create() =>
        Microsoft.Extensions.Options.Options.Create(new SessionOptions
        {
            AbsoluteLifetimeMinutes = 480,
            ActivityTimeoutMinutes = 45,
            MfaPendingTimeoutMinutes = 5
        });
}
