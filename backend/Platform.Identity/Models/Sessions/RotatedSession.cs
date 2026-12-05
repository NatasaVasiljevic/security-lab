namespace Platform.Identity.Models.Sessions;

/// <summary>
/// IDN-11 (#485): the session after a rotation in the caller's transaction. The token is valid only after the
/// caller commits; ExpiresAt is the unchanged absolute expiry of the session (a rotation never extends it).
/// </summary>
/// <param name="Token">Opaque secret for the cookie. Never logged or audited.</param>
public sealed record RotatedSession(string Token, DateTimeOffset ExpiresAt)
{
    // AUD-03: never print the session token.
    public override string ToString() => $"RotatedSession {{ ExpiresAt = {ExpiresAt:O} }}";
}
