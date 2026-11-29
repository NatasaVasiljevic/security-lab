using Platform.Identity.Enums;

namespace Platform.Identity.Models.Sessions;

public sealed record CallerIdentity(
    bool IsAuthenticated,
    Guid? UserId,
    AuthLevel Level,
    Guid? CurrentSessionHandle
    );
