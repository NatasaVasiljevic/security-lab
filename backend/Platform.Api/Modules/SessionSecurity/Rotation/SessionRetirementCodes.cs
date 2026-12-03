// IDN-11 TIM 09
namespace Platform.Api.Modules.SessionSecurity.Rotation;

/// <summary>
/// IDN-11 (D7): stable outcome codes of <see cref="IPreviousSessionRetirement"/>. They stay on the
/// server: a failed retirement gives the client the same generic login error as any other outage.
/// </summary>
internal static class SessionRetirementCodes
{
    /// <summary>The previous session was revoked and the retirement was audited.</summary>
    public const string Retired = "Retired";

    /// <summary>No cookie, or its session is unknown, expired or already revoked.</summary>
    public const string NothingToRetire = "NothingToRetire";

    /// <summary>The new login session, the user or the correlation ID is missing.</summary>
    public const string InvalidRequest = "InvalidRequest";

    /// <summary>The audit record of the retirement was not written (AUD-10).</summary>
    public const string AuditFailed = "AuditFailed";

    /// <summary>The request was cancelled before the retirement started.</summary>
    public const string Cancelled = "Cancelled";
}
