using Platform.Identity.Enums;

namespace Platform.Identity.Models.Sessions;

public sealed record ValidateSession(
    Guid Handle,
    Guid UserId,
    AuthLevel Level
);
