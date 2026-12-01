namespace Platform.Identity.Enums.Accounts;

public enum RegistrationOutcome
{
    Created,
    IdentifierTaken,
    InvalidInput,

    /// <summary>The database or the Audit record failed. Nothing was stored; the client may try again (503).</summary>
    Unavailable
}