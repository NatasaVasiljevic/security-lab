namespace Platform.Identity.Models.Sessions;

public sealed record SessionInfo(
    Guid Handle,
    DateTimeOffset CreatedAt,
    DateTimeOffset LastActivityAt,
    DateTimeOffset ExpiresAt);
