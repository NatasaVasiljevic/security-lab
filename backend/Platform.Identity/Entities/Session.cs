using Platform.Identity.Enums;

namespace Platform.Identity.Entities;


public sealed class Session
{
	private Session() { } //za EF Core
    
    public Session(Guid id, Guid userId, byte[] tokenHash, Guid sessionHandle,
                   AuthLevel authLevel, DateTimeOffset createdAt, DateTimeOffset expiresAt)
    {
        Id = id;
        UserId = userId;
        TokenHash = tokenHash;
        SessionHandle = sessionHandle;
        AuthLevel = authLevel;
        CreatedAt = createdAt;
        ExpiresAt = expiresAt;
        LastActivityAt = createdAt;
    }

    public Guid Id { get; private set; }
    public Guid UserId { get; private set; }

    /// <summary>SHA-256 hash of the session token. The raw token is never stored.</summary>
    public byte[] TokenHash { get; private set; } = default!;

    /// <summary>Public identifier (not a secret) for listing/revoking sessions (IDN-07).</summary>
    public Guid SessionHandle { get; private set; }

    public AuthLevel AuthLevel { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset ExpiresAt { get; private set; }
    public DateTimeOffset LastActivityAt { get; private set; }
    public DateTimeOffset? RevokedAt { get; private set; }

    public void Touch(DateTimeOffset now)
    {
        LastActivityAt = now;
    }

    /// <summary>Marks the session as revoked. The first revocation time is kept.</summary>
    public void Revoke(DateTimeOffset now) => RevokedAt ??= now;

    /// <summary>True while the session is not revoked, expired, or inactive at the given time.</summary>
    public bool IsActiveAt(
        DateTimeOffset now,
        TimeSpan activityTimeout,
        TimeSpan mfaPendingTimeout) =>
        RevokedAt is null &&
        ExpiresAt > now &&
        !HasExceededInactivityTimeoutAt(now, activityTimeout, mfaPendingTimeout);

    /// <summary>
    /// US-14: true when the last request was at least the inactivity timeout ago. An <see cref="AuthLevel.MfaPending"/>
    /// session uses <paramref name="mfaPendingTimeout"/>, every other session <paramref name="activityTimeout"/>.
    /// </summary>
    public bool HasExceededInactivityTimeoutAt(
        DateTimeOffset now,
        TimeSpan activityTimeout,
        TimeSpan mfaPendingTimeout)
    {
        var inactivityTimeout = AuthLevel == AuthLevel.MfaPending
            ? mfaPendingTimeout
            : activityTimeout;

        return now - LastActivityAt >= inactivityTimeout;
    }
}
