using Platform.SessionSecurity.Domain;

// IDN-11 TIM 09
namespace Platform.SessionSecurity.Contracts;

/// <summary>
/// IDN-11: outcome of a rotation. <see cref="NewToken"/> and <see cref="AbsoluteExpiresAt"/> are
/// set only on success and are meant for the host that writes the session cookie; every
/// rejection gives the client the same generic answer.
/// </summary>
public sealed record SessionRotationResult
{
    private SessionRotationResult(bool succeeded, string code, string? newToken, DateTimeOffset? absoluteExpiresAt)
    {
        Succeeded = succeeded;
        Code = code;
        NewToken = newToken;
        AbsoluteExpiresAt = absoluteExpiresAt;
    }

    public bool Succeeded { get; }

    /// <summary>One of <see cref="SessionRotationCodes"/>.</summary>
    public string Code { get; }

    public string? NewToken { get; }

    /// <summary>The absolute expiry carried over from the replaced session (D6): a rotation
    /// never extends it. Used as the cookie's Expires so the replacement session does not
    /// outlive the one it replaced.</summary>
    public DateTimeOffset? AbsoluteExpiresAt { get; }

    public static SessionRotationResult Rotated(string newToken, DateTimeOffset absoluteExpiresAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(newToken);
        return new(true, SessionRotationCodes.Rotated, newToken, absoluteExpiresAt);
    }

    public static SessionRotationResult Rejected(string code)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        if (code == SessionRotationCodes.Rotated)
        {
            throw new ArgumentException("A rejection cannot use the success code.", nameof(code));
        }

        return new(false, code, null, null);
    }

    // AUD-03: never print the new session token.
    public override string ToString() =>
        $"SessionRotationResult {{ Succeeded = {Succeeded}, Code = {Code} }}";
}
