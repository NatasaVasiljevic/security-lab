// IDN-11 TIM 09
namespace Platform.Api.Modules.SessionSecurity.Rotation;

/// <summary>
/// IDN-11 (D7): outcome of retiring the previous session on login. Carries only a stable code from
/// <see cref="SessionRetirementCodes"/>, never a token (AUD-03). On failure the new login session
/// has already been revoked, so the caller only has to refuse the login.
/// </summary>
internal sealed record SessionRetirementResult
{
    private SessionRetirementResult(bool succeeded, string code)
    {
        Succeeded = succeeded;
        Code = code;
    }

    public bool Succeeded { get; }

    /// <summary>One of <see cref="SessionRetirementCodes"/>.</summary>
    public string Code { get; }

    public static SessionRetirementResult Retired { get; } = new(true, SessionRetirementCodes.Retired);

    public static SessionRetirementResult NothingToRetire { get; } =
        new(true, SessionRetirementCodes.NothingToRetire);

    /// <summary>A failure; an empty or successful code becomes <see cref="SessionRetirementCodes.InvalidRequest"/>
    /// (fail-closed, #323).</summary>
    public static SessionRetirementResult Failed(string code) =>
        new(false, string.IsNullOrWhiteSpace(code)
            || code == SessionRetirementCodes.Retired
            || code == SessionRetirementCodes.NothingToRetire
                ? SessionRetirementCodes.InvalidRequest
                : code);
}
