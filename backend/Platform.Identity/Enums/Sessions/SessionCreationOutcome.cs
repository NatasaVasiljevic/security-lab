
namespace Platform.Identity.Enums.Sessions;

/// <summary>Why <c>ISessionCreator.CreateAsync</c> did or did not issue a session (IDN-03, SEC-03).</summary>
public enum SessionCreationOutcome
{
    /// <summary>A session was stored and is in <c>SessionCreationResult.Session</c>.</summary>
    Created,

    /// <summary>
    /// The account was blocked or archived after login checked its status, so no session was stored.
    /// Login answers like any other refused login.
    /// </summary>
    AccountNotActive,

    /// <summary>
    /// The password was verified, but the password hash changed before the session would be stored (password change
    /// or reset, #524). No session was stored. Login answers like any other refused login.
    /// </summary>
    CredentialsOutdated,

    /// <summary>The level is not defined or the store failed, so no session was stored. Login answers 503.</summary>
    Unavailable
}
