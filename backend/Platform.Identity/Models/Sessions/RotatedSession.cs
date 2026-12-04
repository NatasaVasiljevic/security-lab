namespace Platform.Identity.Models.Sessions;

/// <summary>
/// IDN-06 / IDN-11: the session that replaced the current one after a sensitive change. The token is for the
/// cookie only; <paramref name="ExpiresAt"/> is the absolute expiry carried over from the replaced session.
/// </summary>
public sealed record RotatedSession(string Token, DateTimeOffset ExpiresAt)
{
    // AUD-03: never print the session token.
    public override string ToString() => $"RotatedSession {{ ExpiresAt = {ExpiresAt:O} }}";
}
